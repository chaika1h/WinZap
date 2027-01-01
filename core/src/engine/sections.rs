//! Everything beside the chats themselves: profile pictures, archive and
//! mute, the call history, status posts, communities, the media
//! gallery, the profile, and the notifications for new messages.

use std::collections::{BTreeMap, HashSet};
use std::path::Path;
use std::sync::Arc;

use whatsapp_rust::Jid;
use whatsapp_rust::client::Client;
use whatsapp_rust::types::events as wa_events;
use whatsapp_rust::wacore_binary::jid::JidExt;
use whatsapp_rust::waproto::whatsapp as wa;

use serde::Serialize;

use super::{Engine, Event, Input, file_stem, now, seconds};
use crate::store::{Call, CallWith, Group, Label, Message};

/// How long the window tells of a call that was missed and not returned.
const MISSED_KEPT: i64 = 7 * 24 * 60 * 60;

/// What the chat-info pane shows.
#[derive(Debug, Default, Serialize)]
pub(super) struct Details {
    pub chat: String,
    /// `person` or `group`.
    pub kind: String,
    pub name: String,
    /// The number for a person; "Group · 4 members" for a group.
    pub subtitle: String,
    /// A person in the phone's address book.
    pub saved: bool,
    /// A person's about, a group's description.
    pub about: String,
    /// A person's username, without the "@".
    pub username: String,
    /// "Created by Ada Deniz" and when, for a group.
    pub created_by: String,
    pub created_at: i64,
    pub members: Vec<Member>,
    /// The newest downloaded photos, and how many photos the chat has.
    pub media_count: u32,
    pub muted: bool,
    pub archived: bool,
    /// With what the server added (members, description, username); the
    /// first answer, from the archive alone, has none of it.
    pub complete: bool,
    /// Disappearing messages: seconds each lasts, 0 off.
    pub ephemeral: u32,
    /// A group's settings: only admins send messages, edit its info, add
    /// members; new members need an admin's approval.
    pub announce: bool,
    pub locked: bool,
    pub admin_add: bool,
    pub approval: bool,
    pub allow_admin_reports: bool,
    /// A community's group: its community, the community's name and how
    /// many groups it has (0 when not known yet), and whether this is its
    /// announcements group.
    pub community: String,
    pub community_name: String,
    pub community_groups: usize,
    pub announcement: bool,
    /// A business account's profile, as WhatsApp's contact info shows it.
    pub business: Option<Business>,
    /// Official / Meta Verified business account (`verified_level="high"`).
    pub verified: bool,
}

/// A business: its verified name and what its profile says.
#[derive(Debug, Clone, Default, Serialize, serde::Deserialize, PartialEq, Eq)]
pub(super) struct Business {
    pub name: String,
    pub category: String,
    pub description: String,
    pub websites: Vec<String>,
    pub email: String,
    pub address: String,
    /// Official / Meta Verified business account (`verified_level="high"`).
    #[serde(default)]
    pub verified: bool,
    /// Opening hours schedule, when the business configured one.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub hours: Option<BusinessHours>,
}

/// A business account's weekly opening hours and IANA timezone.
#[derive(Debug, Clone, Default, Serialize, serde::Deserialize, PartialEq, Eq)]
pub(super) struct BusinessHours {
    #[serde(default)]
    pub timezone: String,
    #[serde(default)]
    pub entries: Vec<BusinessHourEntry>,
}

/// One opening-hours rule for a day of the week.
#[derive(Debug, Clone, Default, Serialize, serde::Deserialize, PartialEq, Eq)]
pub(super) struct BusinessHourEntry {
    /// "mon", "tue", "wed", "thu", "fri", "sat", "sun".
    pub day: String,
    /// "open_24h", "specific_hours", or "appointment_only".
    pub mode: String,
    /// Minutes past local midnight (0..1440), for `specific_hours`.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub open: Option<u32>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub close: Option<u32>,
}

#[derive(Debug, Clone, Default, Serialize, serde::Deserialize)]
pub(super) struct Member {
    pub id: String,
    pub name: String,
    pub admin: bool,
    pub me: bool,
    /// Their tag in this group ("captain").
    pub label: String,
    /// In our address book; else shown as "~name" with their number.
    pub saved: bool,
    /// "+905551234567", when known.
    pub number: String,
    /// Their id as the group lists them (maybe a LID), for an admin's
    /// changes to them.
    pub jid: String,
}

/// A photo or file to send, as the interface prepared it.
#[derive(Debug, Clone, serde::Deserialize)]
pub struct MediaRequest {
    pub chat: String,
    /// `image`, `video`, `audio`, or `document`.
    pub kind: String,
    /// The file to send.
    pub path: String,
    #[serde(default)]
    pub caption: String,
    #[serde(default)]
    pub mimetype: String,
    #[serde(default)]
    pub file_name: String,
    #[serde(default)]
    pub width: u32,
    #[serde(default)]
    pub height: u32,
    /// A small JPEG preview, base64.
    #[serde(default)]
    pub thumb: String,
    #[serde(default)]
    pub reply_to: Option<String>,
    /// A video's or voice message's length in seconds.
    #[serde(default)]
    pub duration: u32,
    /// A voice message recorded here (`audio` kind): shown as one, with a
    /// microphone, rather than as an audio file.
    #[serde(default)]
    pub ptt: bool,
    /// A video that plays as a GIF: silent, on a loop, by itself.
    #[serde(default)]
    pub gif: bool,
    /// A voice message's loudness over time, base64: 64 values, 0 to 100.
    #[serde(default)]
    pub waveform: String,
    /// View once photo, video, or voice message.
    #[serde(default)]
    pub view_once: bool,
    /// People mentioned in `caption` (JIDs for WhatsApp's `mentioned_jid`).
    #[serde(default)]
    pub mentions: Vec<String>,
    /// The file was made only to be sent (a recording, a view-once photo): it
    /// is deleted once it is. One that couldn't be sent is left (the app
    /// clears those away a day later).
    #[serde(default)]
    pub temporary: bool,
}

/// WhatsApp's limits: a photo up to 16 MB, documents/videos up to 2 GB.
const PHOTO_MAX: u64 = 16 * 1024 * 1024;
const DOCUMENT_MAX: u64 = 2 * 1024 * 1024 * 1024;

/// What the server last said of a chat (its members, description, about),
/// kept in the archive: a chat's info opens with it at once, before the
/// server is asked again (after a start, the answer takes a while).
#[derive(Debug, Default, Serialize, serde::Deserialize)]
struct KeptDetails {
    about: String,
    username: String,
    #[serde(default)]
    business: Option<Business>,
    created_by: String,
    created_at: i64,
    members: Vec<Member>,
    announce: bool,
    locked: bool,
    admin_add: bool,
    approval: bool,
    #[serde(default)]
    allow_admin_reports: bool,
}

/// The most people whose abouts are asked for ahead each session: the
/// newest chats' (five of the info pane's queries).
const ABOUTS_AHEAD: usize = 1000;

/// Whose abouts are asked for ahead: the people of the one-to-one chats,
/// then the groups' members, each once, in the order given, at most `limit`.
fn people_ahead<'a>(
    persons: impl Iterator<Item = &'a str>,
    members: impl Iterator<Item = &'a str>,
    limit: usize,
) -> Vec<String> {
    let mut seen = std::collections::HashSet::new();
    persons
        .chain(members)
        .filter(|id| seen.insert(*id))
        .take(limit)
        .map(str::to_owned)
        .collect()
}

/// Us first, then admins, then our contacts, then everyone else, each by
/// name, as in WhatsApp.
fn sort_members(members: &mut [Member]) {
    members.sort_by(|a, b| {
        b.me.cmp(&a.me)
            .then(b.admin.cmp(&a.admin))
            .then(b.saved.cmp(&a.saved))
            .then(a.name.to_lowercase().cmp(&b.name.to_lowercase()))
    });
}

/// A group's info as the server sends it, for its details.
fn group_extra(metadata: whatsapp_rust::GroupMetadata) -> DetailsExtra {
    use whatsapp_rust::wacore::iq::groups::ParticipantType;
    DetailsExtra {
        about: metadata.description.clone(),
        ephemeral: Some(
            metadata
                .ephemeral
                .as_ref()
                .and_then(|settings| settings.expiration)
                .unwrap_or(0),
        ),
        created_by: metadata.creator_pn.clone().or(metadata.creator.clone()),
        created_at: metadata.creation_time.unwrap_or(0) as i64,
        announce: metadata.is_announcement,
        locked: metadata.is_locked,
        admin_add: matches!(
            metadata.member_add_mode,
            Some(whatsapp_rust::MemberAddMode::AdminAdd)
        ),
        approval: metadata.membership_approval,
        allow_admin_reports: metadata.allow_admin_reports,
        members: metadata
            .participants
            .into_iter()
            .map(|member| {
                let admin = !matches!(member.participant_type, ParticipantType::Member);
                let label = member
                    .details
                    .as_ref()
                    .and_then(|details| details.participant_label.clone())
                    .map(|label| label.to_string())
                    .unwrap_or_default();
                let wire = member.jid.clone();
                (
                    member.phone_number.unwrap_or(member.jid),
                    admin,
                    label,
                    wire,
                )
            })
            .collect(),
        ..DetailsExtra::default()
    }
}

/// The part of a chat's details that comes from the server.
#[derive(Debug, Default)]
pub(super) struct DetailsExtra {
    about: Option<String>,
    username: Option<String>,
    /// True when the username usync query succeeded (so `username: None`
    /// confirms no handle rather than an unchecked field or transient error).
    username_checked: bool,
    business: Option<Business>,
    /// True when the business usync query succeeded (so `business: None`
    /// confirms a non-business rather than a transient timeout).
    business_checked: bool,
    /// A group's disappearing messages, from its info.
    ephemeral: Option<u32>,
    created_by: Option<Jid>,
    created_at: i64,
    /// (member, admin, tag, their id as the group lists them).
    members: Vec<(Jid, bool, String, Jid)>,
    announce: bool,
    locked: bool,
    admin_add: bool,
    approval: bool,
    allow_admin_reports: bool,
}

/// Pictures are looked up again after this long.
const AVATAR_MAX_AGE: i64 = 24 * 60 * 60;
/// Our own sooner: it is always in view, and next to the full one, which is
/// kept for as long.
const OWN_AVATAR_MAX_AGE: i64 = 60 * 60;
/// Messages older than this when they arrive (an offline catch-up) do not
/// pop up.
const NOTIFY_MAX_AGE: i64 = 10 * 60;
pub(super) const STATUS_CHAT: &str = "status@broadcast";

impl Engine {
    // --- profile pictures ----------------------------------------------

    pub(super) fn get_avatar(&mut self, id: String) {
        let mut again = false;
        if let Some((path, fetched)) = self.store.avatar(&id) {
            let most = if self.is_me(&id) {
                OWN_AVATAR_MAX_AGE
            } else {
                AVATAR_MAX_AGE
            };
            let fresh = now() - fetched < most;
            if path.is_empty() {
                if fresh {
                    // Looked up recently: no picture. Said so, as the lookup
                    // did, or the app waits for it (an empty circle where
                    // the initials go, each time it draws them again).
                    self.emit.emit(&Event::Avatar { id: &id, path: "" });
                    return;
                }
            } else if Path::new(&path).is_file() {
                self.emit.emit(&Event::Avatar {
                    id: &id,
                    path: &path,
                });
                if fresh {
                    return;
                }
            }
            // Not looked up lately, or its file is gone: fetched again.
            again = !path.is_empty();
        }
        if !self.connected || !self.avatars_in_flight.insert(id.clone()) {
            return;
        }
        let Some(client) = self.client.clone() else {
            self.avatars_in_flight.remove(&id);
            return;
        };
        let folder = self.dir.join("avatars");
        let slots = self.avatar_slots.clone();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let _slot = slots.acquire_owned().await;
            let what = if again {
                Wanted::PreviewAgain
            } else {
                Wanted::Preview
            };
            let result = fetch_picture(&client, &id, &folder, what).await;
            let _ = inputs.send(Input::AvatarDone { id, result });
        });
    }

    /// A changed picture's full size is fetched again, not kept.
    pub(super) fn forget_full_picture(&self, id: &str) {
        let kept = self
            .dir
            .join("avatars")
            .join(format!("{}.jpg", file_stem(id, "full")));
        let _ = std::fs::remove_file(kept);
    }

    /// The picture at full size, as WhatsApp shows it when a profile
    /// picture is clicked. Kept for an hour; else fetched again.
    pub(super) fn get_full_picture(&mut self, id: String) {
        let folder = self.dir.join("avatars");
        let kept = folder.join(format!("{}.jpg", file_stem(&id, "full")));
        let fresh = std::fs::metadata(&kept)
            .and_then(|meta| meta.modified())
            .ok()
            .and_then(|time| time.elapsed().ok())
            .is_some_and(|age| age.as_secs() < 60 * 60);
        if fresh {
            let path = kept.to_string_lossy();
            return self.emit.emit(&Event::FullPicture {
                id: &id,
                path: &path,
            });
        }
        let Some(client) = self.client.clone() else {
            return self.emit.emit(&Event::FullPicture { id: &id, path: "" });
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let path = match fetch_picture(&client, &id, &folder, Wanted::Full).await {
                Ok(path) => path.unwrap_or_default(),
                Err(error) => {
                    log::info!("full picture not fetched: {error}");
                    String::new()
                }
            };
            let _ = inputs.send(Input::FullPicture { id, path });
        });
    }

    pub(super) fn avatar_done(&mut self, id: String, result: Result<Option<String>, String>) {
        self.avatars_in_flight.remove(&id);
        match result {
            Ok(path) => {
                let path = path.unwrap_or_default();
                let _ = self.store.set_avatar(&id, &path);
                self.emit.emit(&Event::Avatar {
                    id: &id,
                    path: &path,
                });
            }
            // Tried again the next time it is asked for.
            Err(error) => log::debug!("no picture for a chat yet: {error}"),
        }
    }

    pub(super) fn picture_changed(&mut self, update: &wa_events::PictureUpdate) {
        let mut id = self.chat_id(&update.jid);
        // Ours can come under our private id, which no chat need have taught.
        if self.is_me(&id)
            && let Some(me) = &self.me
        {
            id.clone_from(me);
        }
        let _ = self.store.forget_avatar(&id);
        self.forget_full_picture(&id);
        if update.removed {
            let _ = self.store.set_avatar(&id, "");
            self.emit.emit(&Event::Avatar { id: &id, path: "" });
        } else {
            self.get_avatar(id);
        }
    }

    // --- archive and mute ----------------------------------------------

    pub(super) fn archive_chat(&mut self, chat: String, archived: bool) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        // The phone archives a chat only up to the message the change names:
        // a newer message there leaves it where it is.
        let newest = self.store.newest_message(&chat).ok().flatten();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let range = archive_range(&jid, newest);
            let actions = client.chat_actions();
            let result = if archived {
                actions.archive_chat(&jid, Some(range)).await
            } else {
                actions.unarchive_chat(&jid, Some(range)).await
            };
            let input = match result {
                Ok(()) => Input::Archived { chat, archived },
                Err(error) => {
                    Input::Error(format!("Couldn't archive or unarchive the chat: {error}"))
                }
            };
            let _ = inputs.send(input);
        });
    }

    // --- reports ---------------------------------------------------------

    /// A message, or a chat (by its newest message from someone else), sent
    /// to WhatsApp as a report, as WhatsApp's Report does.
    pub(super) fn report(&mut self, chat: String, id: Option<String>) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let from_menu = id.is_some();
        let found = match id {
            Some(id) => self
                .store
                .message(&chat, &id)
                .map(|message| (id, message.ts)),
            None => self.store.newest_from_others(&chat).ok().flatten(),
        };
        let Some((id, ts)) = found else {
            return self.error("There is nothing in this chat to report");
        };
        let original = self.store.original(&chat, &id).ok().flatten();
        let group = jid.is_group();
        let sender = original
            .as_ref()
            .filter(|original| !original.sender.is_empty())
            .and_then(|original| original.sender.parse::<Jid>().ok());
        let request = whatsapp_rust::wacore::types::SpamReportRequest {
            message_id: id,
            message_timestamp: u64::try_from(ts).unwrap_or(0),
            from_jid: Some(jid.clone()),
            participant_jid: if group { sender } else { None },
            group_jid: group.then(|| jid.clone()),
            group_subject: group.then(|| self.store.chat_name(&chat)),
            spam_flow: if from_menu {
                whatsapp_rust::wacore::types::SpamFlow::MessageMenu
            } else if group {
                whatsapp_rust::wacore::types::SpamFlow::GroupInfoReport
            } else {
                whatsapp_rust::wacore::types::SpamFlow::ContactInfo
            },
            raw_message: original
                .map(|original| original.proto)
                .filter(|proto| !proto.is_empty()),
            ..Default::default()
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client.send_spam_report(request).await {
                Ok(_) => Input::Notice("Reported to WhatsApp".to_owned()),
                Err(error) => Input::Error(format!("Couldn't send the report: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn lock_chat(&mut self, chat: String, locked: bool) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let actions = client.chat_actions();
            let result = if locked {
                actions.lock_chat(&jid).await
            } else {
                actions.unlock_chat(&jid).await
            };
            let input = match result {
                Ok(()) => Input::Locked { chat, locked },
                Err(error) => Input::Error(format!("Couldn't lock or unlock the chat: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn lock_changed(&mut self, update: &wa_events::LockChatUpdate) {
        let chat = self.chat_id(&update.jid);
        let _ = self
            .store
            .set_locked(&chat, update.action.locked.unwrap_or(false));
        self.invalidate_stickers();
        self.chats_changed();
    }

    pub(super) fn mute_chat(&mut self, chat: String, muted: bool) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let actions = client.chat_actions();
            let result = if muted {
                actions.mute_chat(&jid).await
            } else {
                actions.unmute_chat(&jid).await
            };
            let input = match result {
                Ok(()) => Input::Muted {
                    chat,
                    until: if muted { -1 } else { 0 },
                },
                Err(error) => Input::Error(format!("Couldn't mute or unmute the chat: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn archive_changed(&mut self, update: &wa_events::ArchiveUpdate) {
        let chat = self.chat_id(&update.jid);
        let _ = self
            .store
            .set_archived(&chat, update.action.archived.unwrap_or(false));
        self.chats_changed();
    }

    pub(super) fn mute_changed(&mut self, update: &wa_events::MuteUpdate) {
        let chat = self.chat_id(&update.jid);
        let until = mute_until(
            update.action.muted.unwrap_or(false),
            update.action.mute_end_timestamp,
        );
        let _ = self.store.set_muted_until(&chat, until);
        self.chats_changed();
    }

    // --- calls -----------------------------------------------------------

    /// A call as the phone's history has it. `replayed`: the history read
    /// again from its start, where a call known here already only corrects
    /// what is kept of it (its line may have been deleted since).
    pub(super) fn call_logged(
        &mut self,
        id: Option<&str>,
        creator: Option<&Jid>,
        from_me: Option<bool>,
        record: &wa::CallLogRecord,
        replayed: bool,
    ) {
        let Some(id) = id.or(record.call_id.as_deref()).filter(|id| !id.is_empty()) else {
            return;
        };
        let kept = self.store.call(id);
        let voice_chat = is_voice_chat(record);
        let result = match record.call_result {
            // Others are in it; that we were, it doesn't say.
            Some(wa::call_log_record::CallResult::ONGOING) if voice_chat => "other",
            result => call_result(result),
        };
        self.resolve_ringing_from_log(id, result);
        // A call offered to this device is somebody's to us, whoever the
        // history says started it.
        let offered_by = self
            .calls
            .offered_by(id)
            .filter(|caller| !self.is_me(caller))
            .map(str::to_owned);
        let from_me = offered_by.is_none()
            && from_me.unwrap_or_else(|| kept.as_ref().is_some_and(|call| call.from_me));
        let caller = match offered_by {
            _ if from_me => String::new(),
            Some(caller) => caller,
            None => creator
                .map(|creator| self.chat_id(creator))
                .unwrap_or_default(),
        };
        let others = self.others_in_record(record, &caller);
        // A group call goes under the group; a call we made, under the first
        // person we called; one we took, under who called.
        let group = record
            .group_jid
            .as_deref()
            .and_then(|group| group.parse::<Jid>().ok())
            .map(|group| self.chat_id(&group))
            .or_else(|| self.group_of_call(id, kept.as_ref()));
        let first = if from_me {
            others.first()
        } else {
            Some(&caller)
        };
        let Some(peer) = group
            .as_ref()
            .or(first)
            .filter(|peer| !peer.is_empty())
            .cloned()
        else {
            return;
        };
        let call = Call {
            id: id.to_owned(),
            peer,
            name: String::new(),
            from_me,
            ts: record.start_time.unwrap_or(0),
            duration: record.duration.unwrap_or(0).max(0),
            video: record.is_video.unwrap_or_else(|| {
                self.calls.offered(id).is_some_and(|offered| offered.video)
                    || kept.as_ref().is_some_and(|call| call.video)
            }),
            result: result.to_owned(),
            voice_chat,
            // Several without a group: the list names them all.
            people: if group.is_none() && others.len() > 1 {
                others.into_iter().map(call_with).collect()
            } else {
                Vec::new()
            },
        };
        // Taken for answered from what ended it here, though nobody talked
        // that we know of: the phone knows better.
        if !matches!(result, "answered" | "other") {
            let _ = self.store.doubt_answer(id);
        }
        let moved = self.keep_call(&call);
        // In its chat too, as WhatsApp shows the phone's calls.
        let starter = if from_me { super::calling::ME } else { &caller };
        let joined = self.people_in_record(record, starter);
        let new = moved || !(replayed && kept.is_some());
        self.call_in_chat_with(&call, &caller, joined, new);
    }

    pub(super) fn call_missed(&mut self, call: &whatsapp_rust::types::call::MissedCall) {
        if self.calls.was_ended(&call.call_id) {
            return;
        }
        let at = call.timestamp.as_secs();
        self.call_resolved(&call.call_id, &call.from, at, "missed");
    }

    /// The Calls list, whole.
    pub(super) fn emit_calls(&self) {
        if let Err(error) = self.store.mark_voice_chats() {
            log::warn!("voice chats among the calls not marked: {error}");
        }
        let mut calls = self.store.calls(1000).unwrap_or_default();
        for call in &mut calls {
            call.name = self.store.chat_name(&call.peer);
            for one in &mut call.people {
                one.name = self.store.chat_name(&one.id);
            }
        }
        let written = self.written_since_missed(&calls);
        self.emit.emit(&Event::Calls { calls, written });
    }

    /// When we last wrote to each person or group whose call was missed
    /// lately, where that was after their last one. A few people's call is
    /// under one of them only, and writing to that one answers nobody else.
    fn written_since_missed(&self, calls: &[Call]) -> BTreeMap<String, i64> {
        let since = now() - MISSED_KEPT;
        let mut written = BTreeMap::new();
        let mut seen = HashSet::new();
        for call in calls.iter().filter(|call| {
            !call.from_me
                && call.ts >= since
                && call.people.is_empty()
                && matches!(call.result.as_str(), "missed" | "cancelled")
        }) {
            // Newest first: each one's last missed call.
            if seen.insert(call.peer.as_str())
                && let Some(ts) = self.store.wrote_after(&call.peer, call.ts)
            {
                written.insert(call.peer.clone(), ts);
            }
        }
        written
    }

    /// The Calls list, in a moment: the history brings its calls one by
    /// one, hundreds at once, and the list goes out once for them all.
    pub(super) fn calls_changed(&mut self) {
        if self.calls_pending {
            return;
        }
        self.calls_pending = true;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            tokio::time::sleep(std::time::Duration::from_millis(500)).await;
            let _ = inputs.send(Input::EmitCalls);
        });
    }

    // --- groups and communities ------------------------------------------

    /// After connecting: which groups and communities we are in. They come
    /// from the server, not the phone.
    pub(super) fn refresh_lists(&mut self) {
        let Some(client) = self.client.clone() else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            match client.groups().list_participating().await {
                Ok(list) => {
                    let groups = list.into_iter().map(group_of).collect();
                    let _ = inputs.send(Input::Groups(groups));
                }
                Err(error) => log::debug!("groups not listed: {error}"),
            }
        });
    }

    pub(super) fn groups_listed(&mut self, groups: Vec<Group>) {
        for group in &groups {
            // Names for groups made after linking, which the history lacked.
            if !group.name.is_empty() && !group.is_community {
                let _ = self.store.touch_chat(&group.id, Some(&group.name), 0, 0);
            }
        }
        let _ = self.store.set_groups(&groups);
        self.emit_chats();
        // The Communities section's list, with the groups as they are now.
        self.emit_communities();
        // Each community's groups, ours or not (those we left among them),
        // asked for once a connection.
        for community in groups.iter().filter(|group| group.is_community) {
            self.fetch_community_quietly(&community.id);
        }
    }

    pub(super) fn emit_communities(&self) {
        let groups = self.store.groups().unwrap_or_default();
        let links = self.community_links(&groups);
        self.emit.emit(&Event::Communities {
            groups,
            links: &links,
        });
    }

    // --- profile ---------------------------------------------------------

    pub(super) fn get_profile(&mut self) {
        #[cfg(feature = "demo")]
        if self.client.is_none() {
            return self.demo_profile();
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        self.emit_profile();
        let me = self.me.clone().unwrap_or_default();
        let Ok(jid) = me.parse::<Jid>() else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let abouts = super::about::fetch_abouts(&client, std::slice::from_ref(&jid)).await;
            let username = match client.mex().get_username().await {
                Ok(own) => Some(own.and_then(|own| own.username).unwrap_or_default()),
                Err(error) => {
                    log::info!("username not fetched: {error}");
                    None
                }
            };
            let _ = inputs.send(Input::OwnProfile {
                about: Some(abouts.get(jid.user.as_str()).cloned().unwrap_or_default()),
                username,
            });
        });
    }

    pub(super) fn own_profile(
        &mut self,
        about: Option<super::about::About>,
        username: Option<String>,
    ) {
        if let Some(about) = about {
            self.own_about = about;
        }
        if let Some(username) = username {
            self.own_username = username;
        }
        self.emit_profile();
    }

    fn emit_profile(&self) {
        let me = self.me.clone().unwrap_or_default();
        let name = self
            .client
            .as_ref()
            .map(|client| client.push_name())
            .unwrap_or_default();
        self.emit.emit(&Event::Profile {
            id: &me,
            name: &name,
            about: &self.own_about.text,
            about_emoji: &self.own_about.emoji,
            about_until: self.own_about.until,
            username: &self.own_username,
        });
    }

    // --- sending photos and files ----------------------------------------

    pub(super) fn send_media(&mut self, request: MediaRequest) {
        if request.chat.parse::<Jid>().is_err() {
            return self.error("This chat has no usable WhatsApp ID");
        }
        let id = self.new_message_id();
        // A photo, video or file shows in the chat at once (with the clock),
        // filling a ring as it uploads, as WhatsApp does; the sent message
        // takes its place. Voice messages are encoded first and small, so those
        // show once they are sent, or can't be now. A view-once one keeps no
        // viewable copy, so it isn't shown before.
        let client = self.client.clone().filter(|client| client.is_logged_in());
        let at_once = request.kind != "audio" || client.is_none();
        let shown = (at_once && !request.view_once)
            .then(|| pending_media(&request, self.media_context(&request), &id))
            .flatten();
        match (shown, client) {
            (Some(shown), _) => {
                let with = super::outbox::With {
                    file: Some(Box::new(request)),
                    ..super::outbox::With::default()
                };
                self.begin_send(shown, None, with);
                self.send_going(&id);
            }
            (None, Some(client)) => self.upload_and_send(client, id, Box::new(request), false),
            (None, None) => self.error("Not connected to WhatsApp"),
        }
    }

    /// What a photo or file answers, and whom its caption mentions.
    pub(super) fn media_context(&self, request: &MediaRequest) -> Option<Box<wa::ContextInfo>> {
        let mentions: Vec<String> = request
            .mentions
            .iter()
            .filter(|id| id.parse::<Jid>().is_ok())
            .cloned()
            .collect();
        let quote = request
            .reply_to
            .as_deref()
            .and_then(|id| self.quote(&request.chat, id));
        if quote.is_none() && mentions.is_empty() {
            return None;
        }
        let mut context = quote.unwrap_or_default();
        context.mentioned_jid = mentions;
        Some(Box::new(context))
    }

    /// Off the loop: the file uploaded, then its message sent as `id`, which
    /// its bubble has already when it is `shown`.
    pub(super) fn upload_and_send(
        &mut self,
        client: Arc<Client>,
        id: String,
        request: Box<MediaRequest>,
        shown: bool,
    ) {
        let (Ok(to), Ok(message_id)) = (
            request.chat.parse::<Jid>(),
            whatsapp_rust::MessageId::new(id.clone()),
        ) else {
            return;
        };
        let context = self.media_context(&request);
        let turn = self.outbox.turn(&request.chat);
        let slots = self.upload_slots.clone();
        let folder = self.dir.join("media");
        let expiration = self.store.ephemeral(&request.chat);
        let inputs = self.inputs.clone();
        let progress: Option<UploadProgress> = shown.then(|| {
            let inputs = inputs.clone();
            let (chat, id) = (request.chat.clone(), id.clone());
            Arc::new(move |percent: u8| {
                let _ = inputs.send(Input::Uploading {
                    chat: chat.clone(),
                    id: id.clone(),
                    percent,
                });
            }) as UploadProgress
        });
        tokio::spawn(async move {
            let sent = send_file(
                &client, to, &request, context, &folder, expiration, message_id, progress, &slots,
                turn,
            )
            .await;
            let input = match sent {
                Ok(input) => {
                    if request.temporary
                        && let Err(error) = std::fs::remove_file(&request.path)
                    {
                        log::warn!("a file made to be sent is left: {error}");
                    }
                    input
                }
                Err(error) => Input::SendFailed {
                    chat: request.chat.clone(),
                    id,
                    error: format!("Couldn't send it: {error}"),
                    offline: !client.is_logged_in(),
                    file: (!shown && !request.view_once).then_some(request),
                },
            };
            let _ = inputs.send(input);
        });
    }

    // --- pins and lists --------------------------------------------------

    pub(super) fn pin_chat(&mut self, chat: String, pinned: bool) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let actions = client.chat_actions();
            let result = if pinned {
                actions.pin_chat(&jid).await
            } else {
                actions.unpin_chat(&jid).await
            };
            let input = match result {
                Ok(()) => Input::Pinned { chat, pinned },
                Err(error) => Input::Error(format!("Couldn't pin or unpin the chat: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// A new list, made the way the phone makes one: a label of the custom
    /// list type, active, after the others.
    pub(super) fn create_list(&mut self, name: String) {
        let name = name.trim().to_owned();
        let Some(client) = self.client.clone().filter(|_| !name.is_empty()) else {
            return;
        };
        let label = Label {
            id: self.store.next_label_id(),
            name,
            list_type: wa::sync_action_value::label_edit_action::ListType::CUSTOM as i32,
            order: self
                .store
                .lists()
                .map(|lists| lists.len() as i32)
                .unwrap_or(0)
                + 1,
            deleted: false,
            active: true,
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            use wa::sync_action_value::label_edit_action::ListType;
            let mut value = wa::SyncActionValue::default();
            value.label_edit_action = whatsapp_rust::waproto::protobuf::MessageField::some({
                let mut edit = wa::sync_action_value::LabelEditAction::default();
                edit.name = Some(label.name.clone());
                edit.color = Some(label.id.parse::<i32>().unwrap_or(0) % 20);
                edit.deleted = Some(false);
                edit.order_index = Some(label.order);
                edit.is_active = Some(true);
                edit.r#type = Some(ListType::CUSTOM);
                edit
            });
            value.timestamp = Some(now() * 1000);
            let result = client
                .send_app_state_action(
                    &whatsapp_rust::schemas::LABEL_EDIT,
                    &[label.id.as_str()],
                    &value,
                )
                .await;
            let input = match result {
                Ok(()) => Input::ListCreated(label),
                Err(error) => Input::Error(format!("Couldn't create the list: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// Another name for a list. The whole of it is written each time, so all
    /// else about it (its colour, its place) is sent again as it was.
    pub(super) fn rename_list(&mut self, list: String, name: String) {
        let name = name.trim().to_owned();
        if name.is_empty() {
            return;
        }
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let order = self.store.label_order(&list);
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let renamed = async {
                let labels = client.labels().guard()?;
                let known = labels.view_all().await?.label(&list).cloned();
                let mut label = known.unwrap_or_else(|| {
                    let mut label = whatsapp_rust::ChatLabel::custom(&list, &name);
                    label.order_index = order;
                    label
                });
                label.name = name.clone();
                labels.write_label(&label).await
            };
            let input = match renamed.await {
                Ok(_) => Input::ListRenamed { list, name },
                Err(error) => Input::Error(format!("Couldn't rename the list: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn delete_list(&mut self, list: String) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client.labels().delete_label(&list).await {
                Ok(()) => Input::ListDeleted { list },
                Err(error) => Input::Error(format!("Couldn't delete the list: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn set_list_chat(&mut self, list: String, chat: String, on: bool) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let labels = client.labels();
            let result = if on {
                labels.add_chat_label(&list, &jid).await
            } else {
                labels.remove_chat_label(&list, &jid).await
            };
            let input = match result {
                Ok(()) => Input::ListChat { list, chat, on },
                Err(error) => Input::Error(format!("Couldn't change the list: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    // --- chat details ----------------------------------------------------

    /// Sends what the archive knows at once, then asks the server for the
    /// rest (a group's members and description, a person's about).
    pub(super) fn chat_details(&mut self, chat: String) {
        let mut details = self.base_details(&chat);
        self.with_kept_details(&mut details);
        self.emit.emit(&Event::ChatDetails { details: &details });
        if details.kind == "person" {
            self.common_groups(&chat);
        }
        // The abouts as last fetched, at once: the server's answer follows.
        let people: Vec<String> = if details.kind == "group" {
            details
                .members
                .iter()
                .map(|member| member.id.split('@').next().unwrap_or_default().to_owned())
                .collect()
        } else {
            vec![chat.split('@').next().unwrap_or_default().to_owned()]
        };
        let kept = self.store.abouts(&people);
        if !kept.is_empty() {
            self.emit.emit(&Event::Abouts {
                chat: &chat,
                abouts: &kept,
            });
        }
        // What the pane should still wait for: the server's info when none
        // was kept, and a person's about when it was never fetched.
        let fetching = self.client.is_some() && self.connected;
        self.emit.emit(&Event::DetailsReady {
            chat: &chat,
            details: fetching && !details.complete,
            about: fetching && details.kind == "person" && kept.is_empty(),
        });
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return;
        };
        let jid = jid.to_user_jid();
        if !self.connected {
            return;
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let mut extra = DetailsExtra::default();
            if jid.is_group() {
                match client.groups().fetch_metadata(&jid).await {
                    Ok(metadata) => extra = group_extra(metadata),
                    Err(error) => {
                        log::debug!("group details not fetched: {error}");
                        return;
                    }
                }
            } else {
                // Resolve a private id (@lid) to its phone number when WhatsApp
                // knows one so business profile, about and future opens use the
                // real number rather than the private id.
                let query_jid = if jid.is_lid() {
                    if let Some(pn) = resolve_lid_to_pn(&client, &jid).await {
                        let _ =
                            inputs.send(Input::AliasesResolved(vec![(jid.clone(), pn.clone())]));
                        pn
                    } else {
                        jid.clone()
                    }
                } else {
                    jid.clone()
                };
                // Business status, username, and about run independently so a
                // slow or unanswered about/username query never holds up the
                // business card.
                let about_client = client.clone();
                let about_inputs = inputs.clone();
                let about_chat = chat.clone();
                let about_jid = jid.clone();
                let about_query_jid = query_jid.clone();
                tokio::spawn(async move {
                    let jids = vec![about_query_jid.clone()];
                    let mut abouts = super::about::fetch_abouts(&about_client, &jids).await;
                    if about_query_jid != about_jid
                        && let Some(about) = abouts.get(about_query_jid.user.as_str()).cloned()
                    {
                        abouts.insert(about_jid.user.to_string(), about);
                    }
                    let _ = about_inputs.send(Input::Abouts {
                        chat: about_chat,
                        asked: jids,
                        abouts,
                    });
                });

                let user_client = client.clone();
                let user_inputs = inputs.clone();
                let user_chat = chat.clone();
                let user_query_jid = query_jid.clone();
                tokio::spawn(async move {
                    if let Ok(Ok(username)) = tokio::time::timeout(
                        std::time::Duration::from_secs(15),
                        super::common::fetch_username(&user_client, &user_query_jid),
                    )
                    .await
                    {
                        let _ = user_inputs.send(Input::DetailsFetched {
                            chat: user_chat,
                            extra: DetailsExtra {
                                username,
                                username_checked: true,
                                ..DetailsExtra::default()
                            },
                        });
                    }
                });

                if let Ok(found) = fetch_business(&client, &query_jid).await {
                    extra.business_checked = true;
                    extra.business = found;
                    let _ = inputs.send(Input::DetailsFetched { chat, extra });
                }
                return;
            }
            // What there is goes at once; the members' abouts, which can be
            // slow, follow on their own.
            let jids: Vec<Jid> = extra
                .members
                .iter()
                .map(|(jid, _, _, _)| jid.clone())
                .collect();
            let _ = inputs.send(Input::DetailsFetched {
                chat: chat.clone(),
                extra,
            });
            let abouts = super::about::fetch_abouts(&client, &jids).await;
            let _ = inputs.send(Input::Abouts {
                chat,
                asked: jids,
                abouts,
            });
        });
    }

    /// What the server said last time, put into the archive's answer, with
    /// the names and contacts as they are now: the info shows complete at
    /// once, and the server's new answer replaces it only if it changed.
    fn with_kept_details(&self, details: &mut Details) {
        let Some(kept) = self
            .store
            .chat_details(&details.chat)
            .and_then(|json| serde_json::from_str::<KeptDetails>(&json).ok())
        else {
            self.with_roster(details);
            return;
        };
        details.complete = true;
        details.about = kept.about;
        details.username = kept.username;
        details.business = kept.business;
        if let Some(business) = details.business.as_mut() {
            let verified = details.verified || business.verified;
            details.verified = verified;
            business.verified = verified;
        }
        if details.kind == "group" {
            details.created_by = kept.created_by;
            details.created_at = kept.created_at;
            details.announce = kept.announce;
            details.locked = kept.locked;
            details.admin_add = kept.admin_add;
            details.approval = kept.approval;
            details.allow_admin_reports = kept.allow_admin_reports;
            details.members = kept
                .members
                .into_iter()
                .map(|mut member| {
                    member.name = self.name_of(&member.id);
                    member.saved = self.store.contact(&member.id).is_some();
                    member.label = self
                        .store
                        .member_label(&details.chat, &member.id)
                        .unwrap_or(member.label);
                    member
                })
                .collect();
            details.subtitle = format!("Group · {} members", details.members.len());
        }
    }

    /// A group whose info was never fetched (joined just now): who is in it,
    /// if the rosters of the groups in common have it. Not who its admins
    /// are, so it isn't complete.
    fn with_roster(&self, details: &mut Details) {
        let Some((_, people)) = self
            .rosters
            .as_ref()
            .and_then(|rosters| rosters.get(&details.chat))
            .filter(|_| details.kind == "group")
        else {
            return;
        };
        details.members = people
            .iter()
            .map(|id| Member {
                id: id.clone(),
                jid: id.clone(),
                me: self.is_me(id),
                saved: self.store.contact(id).is_some(),
                number: id
                    .strip_suffix("@s.whatsapp.net")
                    .map(|user| format!("+{user}"))
                    .unwrap_or_default(),
                name: self.name_of(id),
                label: self
                    .store
                    .member_label(&details.chat, id)
                    .unwrap_or_default(),
                admin: false,
            })
            .collect();
        sort_members(&mut details.members);
        details.subtitle = format!("Group · {} members", details.members.len());
    }

    fn base_details(&self, chat: &str) -> Details {
        let kind = if chat.ends_with("@g.us") {
            "group"
        } else {
            "person"
        };
        let (archived, muted) = self.store.chat_flags(chat);
        let (community, community_name, community_groups, announcement) = if kind == "group" {
            self.community_of(chat).unwrap_or_default()
        } else {
            Default::default()
        };
        Details {
            community,
            community_name,
            community_groups,
            announcement,
            chat: chat.to_owned(),
            kind: kind.to_owned(),
            name: self.store.chat_name(chat),
            saved: kind == "person" && self.store.contact(chat).is_some(),
            subtitle: match kind {
                // Only phone-number ids carry a phone number; private ids
                // (@lid, @hosted.lid) and other non-PN accounts show none, as
                // on WhatsApp.
                "person" if chat.ends_with("@s.whatsapp.net") => {
                    format!("+{}", chat.split('@').next().unwrap_or_default())
                }
                "person" => String::new(),
                _ => "Group".to_owned(),
            },
            media_count: self.store.photo_count(chat),
            muted,
            archived,
            ephemeral: self.store.ephemeral(chat),
            verified: kind == "person" && self.store.is_verified(chat),
            ..Details::default()
        }
    }

    /// Turns disappearing messages on (for `seconds`) or off in a chat, as
    /// the phone does: the group's setting, or a message to the person.
    pub(super) fn set_disappearing(&mut self, chat: String, seconds: u32) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let result = if jid.is_group() {
                client
                    .groups()
                    .set_ephemeral(jid, seconds)
                    .await
                    .map(|()| None)
                    .map_err(|error| error.to_string())
            } else {
                client
                    .set_chat_disappearing_timer(jid, seconds)
                    .await
                    .map(|sent| Some(sent.message_id.to_string()))
                    .map_err(|error| error.to_string())
            };
            let input = match result {
                Ok(id) => Input::Disappearing { chat, seconds, id },
                Err(error) => {
                    Input::Error(format!("Couldn't change disappearing messages: {error}"))
                }
            };
            let _ = inputs.send(input);
        });
    }

    /// Disappearing messages changed in a chat (set here, or by anyone in
    /// it), at `since`.
    pub(super) fn disappearing_set(&mut self, chat: &str, seconds: u32, since: i64) {
        let _ = self.store.set_ephemeral(chat, seconds);
        if since > 0 {
            let _ = self.store.set_ephemeral_since(chat, since);
        }
        self.emit.emit(&Event::Disappearing { chat, seconds });
    }

    /// The line a chat shows where its disappearing messages changed.
    pub(super) fn disappearing_notice(
        &mut self,
        chat: &str,
        id: &str,
        at: i64,
        who: &str,
        seconds: u32,
    ) {
        let notice = Message {
            id: id.to_owned(),
            chat: chat.to_owned(),
            ts: at,
            kind: "system".to_owned(),
            text: disappearing_words(who, seconds),
            ..Message::default()
        };
        let _ = self.file(notice, false);
        self.emit_chats();
    }

    /// Abouts for the info pane open on `chat`: by the number part of each id.
    pub(super) fn abouts_fetched(
        &self,
        chat: &str,
        asked: &[Jid],
        abouts: std::collections::HashMap<String, super::about::About>,
    ) {
        let shown = self.keep_abouts(asked, abouts);
        self.emit.emit(&Event::Abouts {
            chat,
            abouts: &shown,
        });
    }

    /// Abouts kept for the next info to show them (by the number part of
    /// each id), and returned as an info pane shows them.
    pub(super) fn keep_abouts(
        &self,
        asked: &[Jid],
        abouts: std::collections::HashMap<String, super::about::About>,
    ) -> std::collections::HashMap<String, String> {
        let mut shown: std::collections::HashMap<String, String> = abouts
            .iter()
            .map(|(key, about)| (key.clone(), about.shown()))
            .collect();
        // Also under the id the interface knows each person by (their number,
        // where they were asked about by LID).
        for jid in asked {
            if let Some(about) = abouts.get(jid.user.as_str()) {
                let id = self.chat_id(jid);
                let key = id.split('@').next().unwrap_or_default().to_owned();
                shown.entry(key).or_insert_with(|| about.shown());
            }
        }
        // Kept for the next opening, shown before the server answers again.
        let _ = self.store.set_abouts(&shown);
        shown
    }

    /// Once a session, when WhatsApp connects: every group's info in one
    /// query (as WhatsApp's own apps ask for it), kept as each group's would
    /// be when its info opens. A group's info then opens whole even the
    /// first time, its members and description there at once.
    pub(super) fn fetch_group_details(&mut self) {
        if self.groups_fetched || self.groups_fetching || self.store.is_empty() {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        self.groups_fetching = true;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            use whatsapp_rust::wacore::iq::groups::GroupParticipatingIq;
            match client.execute(GroupParticipatingIq::new()).await {
                Ok(response) => {
                    let groups = response
                        .groups
                        .into_iter()
                        .map(|group| {
                            let metadata = whatsapp_rust::GroupMetadata::from(group);
                            (metadata.id.clone(), group_extra(metadata))
                        })
                        .collect();
                    let _ = inputs.send(Input::GroupsFetched(Some(groups)));
                }
                Err(error) => {
                    log::debug!("groups' details not fetched: {error}");
                    let _ = inputs.send(Input::GroupsFetched(None));
                }
            }
        });
    }

    /// Every group's info, kept for its next opening (see fetch_group_details):
    /// only the archive's groups, so none is added to the chat list by it.
    pub(super) fn groups_fetched(&mut self, groups: Option<Vec<(Jid, DetailsExtra)>>) {
        self.groups_fetching = false;
        let Some(groups) = groups else {
            // Transient IQ failure: keep `groups_fetched = false` so a later
            // reconnect can retry, while still fetching 1:1 abouts if chats exist.
            self.fetch_abouts_ahead();
            return;
        };
        self.groups_fetched = true;
        let mut kept = 0;
        let _ = self.store.begin();
        for (jid, extra) in groups {
            let chat = self.chat_id(&jid);
            if self.store.has_chat(&chat) {
                self.details_fetched(chat, extra, false);
                kept += 1;
            }
        }
        let _ = self.store.commit();
        log::info!("Kept the info of {kept} groups");
        self.fetch_abouts_ahead();
    }

    /// Once a session, after the groups' info: the abouts of the people of
    /// the one-to-one chats and of the groups' members, kept as an info pane
    /// keeps them, so a person's info and a group's members show theirs the
    /// first time too. The query an info pane sends, 200 people at a time;
    /// the newest chats' people first, as many as ABOUTS_AHEAD.
    pub(super) fn fetch_abouts_ahead(&mut self) {
        let Some(client) = self.client.clone() else {
            return;
        };
        let chats = self.store.chats().unwrap_or_default();
        let persons = chats
            .iter()
            .filter(|chat| chat.kind == "person" && !self.is_me(&chat.id))
            .map(|chat| chat.id.as_str());
        let members = chats
            .iter()
            .filter(|chat| chat.kind == "group")
            .filter_map(|chat| self.group_members.get(&chat.id))
            .flatten()
            .filter(|id| !self.is_me(id))
            .map(String::as_str);
        let people: Vec<Jid> = people_ahead(persons, members, ABOUTS_AHEAD)
            .iter()
            .filter_map(|id| id.parse().ok())
            .collect();
        if people.is_empty() {
            return;
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let abouts = super::about::fetch_abouts(&client, &people).await;
            let _ = inputs.send(Input::AboutsAhead {
                asked: people,
                abouts,
            });
        });
    }

    /// A chat's info from the server: kept for its next opening, and sent
    /// to the info pane when `shown` (it was asked for there).
    pub(super) fn details_fetched(&mut self, chat: String, extra: DetailsExtra, shown: bool) {
        if let Some(seconds) = extra.ephemeral {
            let _ = self.store.set_ephemeral(&chat, seconds);
        }
        let is_group = chat.ends_with("@g.us");
        let existing_kept = if !is_group && (!extra.business_checked || !extra.username_checked) {
            self.store
                .chat_details(&chat)
                .and_then(|json| serde_json::from_str::<KeptDetails>(&json).ok())
        } else {
            None
        };
        if !is_group {
            // Skip partial updates that carry nothing new (or an empty username
            // arriving before the business check has written the first entry).
            if !extra.business_checked && !extra.username_checked {
                return;
            }
            if !extra.business_checked && extra.username_checked {
                let new_username = extra.username.as_deref().unwrap_or_default();
                match &existing_kept {
                    Some(kept) if kept.username == new_username => return,
                    None if new_username.is_empty() => return,
                    _ => {}
                }
            }
        }
        // Background preloads only persist `KeptDetails`, so skip `base_details`
        // (which loads media thumbnails and counts from SQLite for the info pane).
        let mut details = if shown {
            self.base_details(&chat)
        } else {
            Details {
                chat: chat.clone(),
                kind: if is_group { "group" } else { "person" }.to_owned(),
                ..Details::default()
            }
        };
        details.complete = true;
        details.about = extra.about.unwrap_or_default();
        details.username = if is_group || extra.username_checked {
            extra.username.unwrap_or_default()
        } else {
            existing_kept
                .as_ref()
                .map(|kept| kept.username.clone())
                .unwrap_or_default()
        };
        let mut chats_dirty = false;
        // Someone known only by their private id (their number hidden) and
        // unnamed: called by their username, as WhatsApp does, not the id's
        // digits (which read as a phone number).
        if details.kind == "person"
            && chat.ends_with("@lid")
            && !details.username.is_empty()
            && self.store.contact(&chat).is_none()
            && self.store.name(&chat).is_none_or(|name| name.is_empty())
        {
            let _ = self
                .store
                .set_name(&chat, &format!("@{}", details.username));
            details.name = self.store.chat_name(&chat);
            chats_dirty = true;
        }
        // A business goes by its verified name (unless saved under another).
        if let Some(business) = &extra.business
            && !business.name.is_empty()
            && self.store.contact(&chat).is_none()
            && self.store.name(&chat).as_deref() != Some(business.name.as_str())
        {
            let _ = self.store.set_name(&chat, &business.name);
            details.name = self.store.chat_name(&chat);
            chats_dirty = true;
        }
        if extra.business_checked {
            let verified = extra.business.as_ref().is_some_and(|b| b.verified);
            details.verified = verified;
            details.business = extra.business;
            if details.kind == "person" && self.store.set_verified(&chat, verified).unwrap_or(false)
            {
                chats_dirty = true;
            }
        } else if let Some(kept) = existing_kept {
            // Keep what was previously known when this update only carries
            // another field (such as username) or on a transient error.
            details.business = kept.business;
            if let Some(business) = details.business.as_mut() {
                let verified = details.verified || business.verified;
                details.verified = verified;
                business.verified = verified;
            }
        }
        if chats_dirty {
            self.chats_changed();
        }
        if details.kind == "group" {
            details.created_by = extra
                .created_by
                .map(|jid| self.name_of(&self.chat_id(&jid)))
                .unwrap_or_default();
            details.created_at = extra.created_at;
            details.announce = extra.announce;
            details.locked = extra.locked;
            details.admin_add = extra.admin_add;
            details.approval = extra.approval;
            details.allow_admin_reports = extra.allow_admin_reports;
            for (jid, _, _, wire) in &extra.members {
                self.learn_alias(wire, jid);
                self.learn_alias(jid, wire);
            }
            // The tags, kept for the messages too.
            self.labels_learned(
                &chat,
                extra
                    .members
                    .iter()
                    .map(|(jid, _, label, _)| (jid.clone(), label.clone()))
                    .collect(),
            );
            let mut members: Vec<Member> = extra
                .members
                .iter()
                .map(|(jid, admin, label, wire)| {
                    let id = self.chat_id(jid);
                    Member {
                        jid: wire.to_string(),
                        me: self.is_me(&id),
                        saved: self.store.contact(&id).is_some(),
                        number: id
                            .strip_suffix("@s.whatsapp.net")
                            .map(|user| format!("+{user}"))
                            .unwrap_or_default(),
                        name: self.name_of(&id),
                        // The group's info, else what history and messages
                        // taught; ours just set, over an older info.
                        label: if label.is_empty()
                            || (self.is_me(&id) && self.own_label_fresh(&chat))
                        {
                            self.store.member_label(&chat, &id).unwrap_or_default()
                        } else {
                            label.clone()
                        },
                        id,
                        admin: *admin,
                    }
                })
                .collect();
            sort_members(&mut members);
            details.subtitle = format!("Group · {} members", members.len());
            // Keeps the members for the ticks and the header too.
            let others: Vec<String> = members
                .iter()
                .filter(|m| !m.me)
                .map(|m| m.id.clone())
                .collect();
            self.group_sizes
                .insert(chat.clone(), Some(others.len().max(1)));
            self.group_members.insert(chat.clone(), others);
            for id in self.store.group_receipt_ids(&chat).unwrap_or_default() {
                self.settle_group_status(&chat, &id);
            }
            details.members = members;
        }
        // Kept for the next opening, before the server answers again.
        let kept = KeptDetails {
            about: details.about.clone(),
            username: details.username.clone(),
            business: details.business.clone(),
            created_by: details.created_by.clone(),
            created_at: details.created_at,
            members: details.members.clone(),
            announce: details.announce,
            locked: details.locked,
            admin_add: details.admin_add,
            approval: details.approval,
            allow_admin_reports: details.allow_admin_reports,
        };
        if let Ok(json) = serde_json::to_string(&kept) {
            let _ = self.store.set_chat_details(&chat, &json);
        }
        if shown {
            self.emit.emit(&Event::ChatDetails { details: &details });
        }
    }

    // --- businesses & unresolved private ids -----------------------------

    /// What the chats don't say of themselves: every group's info, whose
    /// number is behind a private id, and what businesses are called.
    pub(super) fn ask_about_chats(&mut self) {
        self.fetch_group_details();
        self.reconcile_lid_chats();
        self.name_businesses();
    }

    /// There was no answer about these: they are asked about another time.
    pub(super) fn ask_again(&mut self, ids: &[String]) {
        for id in ids {
            self.lids_asked.remove(id);
            self.businesses_asked.remove(id);
        }
    }

    /// The person chats filed under a private id that weren't asked about
    /// this session; they count as asked from here on.
    pub(super) fn lids_to_ask(&mut self) -> Vec<Jid> {
        let mut lids = Vec::new();
        for chat in self.store.chats().unwrap_or_default() {
            if chat.kind != "person" || self.is_me(&chat.id) {
                continue;
            }
            if !chat.id.ends_with("@lid") && !chat.id.ends_with("@hosted.lid") {
                continue;
            }
            if let Ok(jid) = chat.id.parse::<Jid>() {
                let user = jid.to_user_jid();
                if user.is_lid() && self.lids_asked.insert(user.to_non_ad_string()) {
                    lids.push(user);
                }
            }
        }
        lids
    }

    /// Reconciles the person chats still filed under a private id (`@lid`)
    /// against the library's LID/PN cache and a live usync lookup, moving
    /// them under their phone number once WhatsApp reveals it.
    pub(super) fn reconcile_lid_chats(&mut self) {
        let Some(client) = self.client.clone() else {
            return;
        };
        let lids = self.lids_to_ask();
        if lids.is_empty() {
            return;
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let mut resolved = Vec::new();
            let mut unresolved = Vec::new();
            for lid in lids {
                if let Ok(Some(entry)) = client.get_lid_pn_entry(&lid).await
                    && let Ok(pn) = format!("{}@s.whatsapp.net", entry.phone_number).parse::<Jid>()
                {
                    resolved.push((lid, pn));
                } else {
                    unresolved.push(lid);
                }
            }
            for batch in unresolved.chunks(50) {
                let Ok(Ok(found)) = tokio::time::timeout(
                    std::time::Duration::from_secs(15),
                    client.contacts().get_user_info(batch),
                )
                .await
                else {
                    let _ = inputs.send(Input::AskAgain(ids_of(batch)));
                    continue;
                };
                for info in found.into_values() {
                    if let Some(pn) = info.pn_jid {
                        let lid = info.jid.to_user_jid();
                        let pn = pn.to_user_jid();
                        if lid.is_lid() && pn.is_pn() {
                            resolved.push((lid, pn));
                        }
                    }
                }
            }
            if !resolved.is_empty() {
                let _ = inputs.send(Input::AliasesResolved(resolved));
            }
        });
    }

    /// Merges `@lid` chats whose phone numbers were resolved in the background,
    /// then refreshes business verification on each newly resolved number.
    pub(super) fn aliases_resolved(&mut self, pairs: Vec<(Jid, Jid)>) {
        let mut changed = false;
        let mut refresh = Vec::new();
        for (lid, pn) in pairs {
            let lid_user = lid.to_user_jid();
            let pn_user = pn.to_user_jid();
            if !lid_user.is_lid() || !pn_user.is_pn() {
                continue;
            }
            let lid_id = lid_user.to_non_ad_string();
            let pn_id = pn_user.to_non_ad_string();
            let had_old = self.store.has_chat(&lid_id)
                || self.store.has_chat(&lid.to_non_ad_string())
                || self.store.alias(&lid_id).as_deref() != Some(pn_id.as_str());
            self.learn_alias(&lid, &pn);
            if had_old {
                changed = true;
                refresh.push(pn_user);
            }
        }
        if changed {
            self.chats_changed();
            for pn in refresh {
                self.refresh_business_verification(pn);
            }
        }
    }

    /// The recent person chats, and any still known only by their number,
    /// that weren't asked about this session; they count as asked from here
    /// on.
    pub(super) fn businesses_to_ask(&mut self) -> Vec<Jid> {
        let mut to_ask = Vec::new();
        let mut recent_count = 0usize;
        for chat in self.store.chats().unwrap_or_default() {
            if chat.kind != "person" || self.is_me(&chat.id) {
                continue;
            }
            let unnamed =
                self.store.contact(&chat.id).is_none() && self.store.name(&chat.id).is_none();
            if recent_count >= 250 && !unnamed {
                continue;
            }
            recent_count += 1;
            if let Ok(jid) = chat.id.parse::<Jid>() {
                let user = jid.to_user_jid();
                if self.businesses_asked.insert(user.to_non_ad_string()) {
                    to_ask.push(user);
                }
            }
        }
        to_ask
    }

    /// Asks for businesses' verified names and official verification badges
    /// (`verified_level="high"`). The answers come fifty at a time, the
    /// newest chats' first.
    pub(super) fn name_businesses(&mut self) {
        let Some(client) = self.client.clone() else {
            return;
        };
        let to_ask = self.businesses_to_ask();
        if to_ask.is_empty() {
            return;
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            for batch in to_ask.chunks(50) {
                let Ok(found) = fetch_business_usync(&client, batch).await else {
                    let _ = inputs.send(Input::AskAgain(ids_of(batch)));
                    continue;
                };
                let synced: Vec<_> = found
                    .into_iter()
                    .map(|(jid, info)| {
                        (
                            jid.to_user_jid().to_non_ad_string(),
                            info.name,
                            info.verified,
                        )
                    })
                    .collect();
                if !synced.is_empty() {
                    let _ = inputs.send(Input::BusinessSync(synced));
                }
            }
        });
    }

    /// Re-queries a single business account's verified name and verification
    /// level after WhatsApp notifies us of a business status update.
    pub(super) fn refresh_business_verification(&self, jid: Jid) {
        let Some(client) = self.client.clone() else {
            return;
        };
        let jid = jid.to_user_jid();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let Ok(found) = fetch_business_usync(&client, std::slice::from_ref(&jid)).await else {
                return;
            };
            let synced: Vec<_> = found
                .into_iter()
                .map(|(id, info)| {
                    (
                        id.to_user_jid().to_non_ad_string(),
                        info.name,
                        info.verified,
                    )
                })
                .collect();
            if !synced.is_empty() {
                let _ = inputs.send(Input::BusinessSync(synced));
            }
        });
    }

    pub(super) fn businesses_synced(&mut self, synced: Vec<(String, Option<String>, bool)>) {
        let mut changed = false;
        for (id, name, verified) in synced {
            let Ok(jid) = id.parse::<Jid>() else {
                continue;
            };
            let chat = self.chat_id(&jid);
            if let Some(name) = name
                && self.store.contact(&chat).is_none()
                && self.store.name(&chat).as_deref() != Some(name.as_str())
            {
                let _ = self.store.set_name(&chat, &name);
                changed = true;
            }
            if self.store.set_verified(&chat, verified).unwrap_or(false) {
                changed = true;
            }
        }
        if changed {
            self.chats_changed();
        }
    }

    // --- notifications ---------------------------------------------------

    /// A new message from someone else, live: the interface decides whether
    /// to pop it up (not for the chat on screen). Nothing for our own
    /// messages, muted chats, statuses, or an offline catch-up.
    pub(super) fn maybe_notify(&self, message: &Message) {
        if message.from_me
            || message.chat == STATUS_CHAT
            || now() - message.ts > NOTIFY_MAX_AGE
            || self.store.is_muted(&message.chat)
        {
            return;
        }
        let group = message.chat.ends_with("@g.us");
        let unread = self
            .store
            .unread_state(&message.chat)
            .ok()
            .flatten()
            .map(|(unread, _)| unread)
            .unwrap_or(1);
        let avatar = self
            .store
            .avatar(&message.chat)
            .map(|(path, _)| path)
            .unwrap_or_default();
        let text = if message.kind == "image" && !message.caption.is_empty() {
            format!("📷 {}", message.caption)
        } else {
            message.text.clone()
        };
        let is_visual = matches!(
            message.kind.as_str(),
            "image" | "video" | "ptv" | "gif" | "sticker"
        );
        let media_path = if is_visual && !message.media_path.is_empty() {
            message.media_path.as_str()
        } else {
            ""
        };
        // A reply to one of ours says so, as the bubble does.
        let reply_to_me = (!message.quote_id.is_empty()
            && (self.is_me(&message.quote_sender)
                || self.store.is_mine(&message.chat, &message.quote_id)))
        .then_some(message.quote_text.as_str());
        self.emit.emit(&Event::Notify {
            chat: &message.chat,
            id: &message.id,
            title: &self.store.chat_name(&message.chat),
            sender: if group { &message.sender_name } else { "" },
            text: &text,
            unread,
            avatar: &avatar,
            reaction: "",
            kind: &message.kind,
            file_size: message.file_size,
            media_path,
            reply_to_me,
            about_kind: if reply_to_me.is_some() {
                &message.quote_kind
            } else {
                ""
            },
        });
    }

    /// Someone reacted to one of our messages, live: the interface decides
    /// whether to tell (WhatsApp's "reaction notifications", off by default).
    pub(super) fn maybe_notify_reaction(
        &self,
        chat: &str,
        id: &str,
        reactor: &str,
        emoji: &str,
        ts_ms: i64,
    ) {
        if reactor.is_empty()
            || emoji.is_empty()
            || chat == STATUS_CHAT
            || now() - ts_ms / 1000 > NOTIFY_MAX_AGE
            || self.store.is_muted(chat)
            || !self.store.is_mine(chat, id)
        {
            return;
        }
        let (text, about_kind) = self
            .store
            .original(chat, id)
            .ok()
            .flatten()
            .map(|original| (original.text, original.kind))
            .unwrap_or_default();
        let text: String = text.chars().take(80).collect();
        let avatar = self
            .store
            .avatar(chat)
            .map(|(path, _)| path)
            .unwrap_or_default();
        let group = chat.ends_with("@g.us");
        let sender = self.name_of(reactor);
        self.emit.emit(&Event::Notify {
            chat,
            id,
            title: &self.store.chat_name(chat),
            sender: if group { &sender } else { "" },
            text: &text,
            unread: 0,
            avatar: &avatar,
            reaction: emoji,
            kind: "",
            file_size: 0,
            media_path: "",
            reply_to_me: None,
            about_kind: &about_kind,
        });
    }
}

/// Uploads the file, sends the message, and files it like any message we
/// sent; a photo keeps the local copy as its downloaded picture.
/// Told how much of an upload has gone (0–99; the send itself finishes it).
pub(super) type UploadProgress = Arc<dyn Fn(u8) + Send + Sync>;

/// The bubble for a photo, video or file while it uploads: the message as it
/// will be sent, minus what only the upload gives (its keys and address), so
/// the sent one matches it and takes its place.
pub(super) fn pending_media(
    request: &MediaRequest,
    context: Option<Box<wa::ContextInfo>>,
    id: &str,
) -> Option<Message> {
    use whatsapp_rust::waproto::protobuf::MessageField;
    let caption = Some(request.caption.trim().to_owned()).filter(|caption| !caption.is_empty());
    let mimetype = Some(request.mimetype.clone()).filter(|kind| !kind.is_empty());
    let thumb = {
        use base64::Engine as _;
        base64::engine::general_purpose::STANDARD
            .decode(&request.thumb)
            .ok()
            .filter(|thumb| !thumb.is_empty())
    };
    let size = std::fs::metadata(&request.path).map(|meta| meta.len()).ok();
    let context = context
        .map(|context| MessageField::some(*context))
        .unwrap_or_default();
    let mut proto = wa::Message::default();
    match request.kind.as_str() {
        "image" => {
            let mut image = wa::message::ImageMessage::default();
            image.caption = caption;
            image.mimetype = mimetype;
            image.jpeg_thumbnail = thumb;
            image.file_length = size;
            image.width = Some(request.width).filter(|width| *width > 0);
            image.height = Some(request.height).filter(|height| *height > 0);
            image.context_info = context;
            proto.image_message = MessageField::some(image);
        }
        "video" => {
            let mut video = wa::message::VideoMessage::default();
            video.caption = caption;
            video.mimetype = mimetype;
            video.jpeg_thumbnail = thumb;
            video.file_length = size;
            video.seconds = Some(request.duration).filter(|seconds| *seconds > 0);
            video.gif_playback = request.gif.then_some(true);
            video.width = Some(request.width).filter(|width| *width > 0);
            video.height = Some(request.height).filter(|height| *height > 0);
            video.context_info = context;
            proto.video_message = MessageField::some(video);
        }
        "document" => {
            let mut document = wa::message::DocumentMessage::default();
            document.caption = caption;
            document.mimetype = mimetype;
            document.file_name = Some(request.file_name.clone()).filter(|name| !name.is_empty());
            document.title = document.file_name.clone();
            document.jpeg_thumbnail = thumb;
            document.file_length = size;
            document.context_info = context;
            proto.document_message = MessageField::some(document);
        }
        "audio" => {
            let mut audio = wa::message::AudioMessage::default();
            audio.mimetype = mimetype;
            audio.file_length = size;
            audio.seconds = Some(request.duration).filter(|seconds| *seconds > 0);
            audio.ptt = Some(request.ptt);
            audio.context_info = context;
            proto.audio_message = MessageField::some(audio);
        }
        _ => return None,
    }
    let mut shown = super::content::content(&proto)?;
    shown.id = id.to_owned();
    shown.chat = request.chat.clone();
    shown.from_me = true;
    shown.ts = now();
    shown.status = 0;
    shown.pending = true;
    // Our own file, shown from where it is until the sent copy is kept.
    shown.media_path = request.path.clone();
    Some(shown)
}

/// Encrypts and uploads `bytes`, reporting how much has been sent. The
/// upload streams from a reader the HTTP client pulls from as it sends, so
/// what it has read is what has gone (give or take a socket buffer).
async fn upload_with_progress(
    client: &Arc<Client>,
    bytes: Vec<u8>,
    kind: whatsapp_rust::download::MediaType,
    progress: UploadProgress,
) -> Result<whatsapp_rust::upload::UploadResponse, String> {
    let (cipher, info) = tokio::task::spawn_blocking(move || {
        let mut cipher = Vec::with_capacity(bytes.len() + 64);
        whatsapp_rust::wacore::upload::encrypt_media_streaming(
            std::io::Cursor::new(bytes),
            &mut cipher,
            kind,
        )
        .map(|info| (cipher, info))
        .map_err(|error| error.to_string())
    })
    .await
    .map_err(|error| error.to_string())??;
    progress(0);
    let source = ProgressSource {
        data: Arc::new(cipher),
        progress,
        last: Arc::new(std::sync::atomic::AtomicU8::new(0)),
    };
    client
        .upload_stream(source, info, kind)
        .await
        .map_err(|error| error.to_string())
}

/// The encrypted file, read out to the upload with its progress counted.
struct ProgressSource {
    data: Arc<Vec<u8>>,
    progress: UploadProgress,
    last: Arc<std::sync::atomic::AtomicU8>,
}

impl whatsapp_rust::wacore::upload::UploadSource for ProgressSource {
    fn len(&self) -> u64 {
        self.data.len() as u64
    }

    fn reader_from(&self, offset: u64) -> std::io::Result<Box<dyn std::io::Read + Send>> {
        Ok(Box::new(ProgressReader {
            data: Arc::clone(&self.data),
            position: usize::try_from(offset)
                .unwrap_or(self.data.len())
                .min(self.data.len()),
            progress: Arc::clone(&self.progress),
            last: Arc::clone(&self.last),
        }))
    }
}

struct ProgressReader {
    data: Arc<Vec<u8>>,
    position: usize,
    progress: UploadProgress,
    last: Arc<std::sync::atomic::AtomicU8>,
}

impl std::io::Read for ProgressReader {
    fn read(&mut self, buffer: &mut [u8]) -> std::io::Result<usize> {
        let rest = &self.data[self.position..];
        let count = rest.len().min(buffer.len());
        buffer[..count].copy_from_slice(&rest[..count]);
        self.position += count;
        // Up to 99: the last bytes read are still on their way, and the
        // message itself is sent after.
        let percent = (self.position as u64 * 100 / self.data.len().max(1) as u64).min(99) as u8;
        if self
            .last
            .swap(percent, std::sync::atomic::Ordering::Relaxed)
            != percent
        {
            (self.progress)(percent);
        }
        Ok(count)
    }
}

#[allow(clippy::too_many_arguments)]
async fn send_file(
    client: &Arc<Client>,
    to: Jid,
    request: &MediaRequest,
    context: Option<Box<wa::ContextInfo>>,
    folder: &Path,
    expiration: u32,
    message_id: whatsapp_rust::MessageId,
    progress: Option<UploadProgress>,
    slots: &tokio::sync::Semaphore,
    mut turn: super::outbox::Turn,
) -> Result<Input, String> {
    use whatsapp_rust::download::MediaType;
    use whatsapp_rust::media::{
        AudioOptions, DocumentOptions, ImageOptions, VideoOptions, audio_message, document_message,
        image_message, video_message,
    };
    use whatsapp_rust::upload::UploadOptions;
    let photo = request.kind == "image";
    let video = request.kind == "video";
    let audio = request.kind == "audio";
    let limit = if photo { PHOTO_MAX } else { DOCUMENT_MAX };
    let is_wav_ext = audio
        && Path::new(&request.path)
            .extension()
            .and_then(|e| e.to_str())
            .is_some_and(|e| e.eq_ignore_ascii_case("wav"));
    let size = std::fs::metadata(&request.path)
        .map_err(|error| error.to_string())?
        .len();
    // Uncompressed WAV voice recordings shrink ~20x when Opus-encoded below,
    // so check their final size after encoding instead of before.
    if !is_wav_ext && size > limit {
        return Err(format!(
            "the file is larger than {} MB",
            limit / (1024 * 1024)
        ));
    }
    // A few at once: each is whole in memory while it goes up.
    let slot = slots.acquire().await;
    let path = request.path.clone();
    let mut bytes = tokio::task::spawn_blocking(move || std::fs::read(path))
        .await
        .map_err(|error| error.to_string())?
        .map_err(|error| error.to_string())?;
    // A voice message recorded here comes as WAV: WhatsApp plays only Opus
    // in Ogg as one, so it is turned into that, with its bars.
    let mut request = request.clone();
    let mut voice_copy = None;
    if audio && super::voice::is_wav(&bytes) {
        let wav = std::mem::take(&mut bytes);
        let voice = tokio::task::spawn_blocking(move || super::voice::encode(&wav))
            .await
            .map_err(|error| error.to_string())??;
        use base64::Engine as _;
        request.mimetype = "audio/ogg; codecs=opus".to_owned();
        request.waveform = base64::engine::general_purpose::STANDARD.encode(&voice.waveform);
        request.duration = voice.seconds;
        request.ptt = true;
        voice_copy = Some(voice.ogg.clone());
        bytes = voice.ogg;
    }
    if bytes.len() as u64 > limit {
        return Err(format!(
            "the file is larger than {} MB",
            limit / (1024 * 1024)
        ));
    }
    let request = &request;
    // The media type picks the keys the file is encrypted with: a video
    // or voice message needs its own, or the other side cannot open it.
    let kind = if photo {
        MediaType::Image
    } else if video {
        MediaType::Video
    } else if audio {
        MediaType::Audio
    } else {
        MediaType::Document
    };
    let upload = match progress {
        Some(progress) => upload_with_progress(client, bytes, kind, progress).await?,
        None => client
            .upload(bytes, kind, UploadOptions::new())
            .await
            .map_err(|error| error.to_string())?,
    };
    drop(slot);
    let caption = Some(request.caption.trim().to_owned()).filter(|caption| !caption.is_empty());
    let thumb = {
        use base64::Engine as _;
        base64::engine::general_purpose::STANDARD
            .decode(&request.thumb)
            .ok()
            .filter(|thumb| !thumb.is_empty())
    };
    let message = if photo {
        let mut options = ImageOptions::default();
        options.caption = caption;
        options.mimetype = Some(request.mimetype.clone()).filter(|kind| !kind.is_empty());
        options.jpeg_thumbnail = thumb;
        options.context_info = context;
        let mut message = image_message(upload, options);
        if let Some(image) = message.image_message.as_option_mut() {
            image.width = Some(request.width).filter(|width| *width > 0);
            image.height = Some(request.height).filter(|height| *height > 0);
        }
        message
    } else if video {
        let mut options = VideoOptions::default();
        options.caption = caption;
        options.mimetype = Some(request.mimetype.clone()).filter(|kind| !kind.is_empty());
        options.jpeg_thumbnail = thumb;
        options.duration_seconds = Some(request.duration).filter(|seconds| *seconds > 0);
        options.gif_playback = request.gif.then_some(true);
        options.context_info = context;
        let mut message = video_message(upload, options);
        if let Some(video) = message.video_message.as_option_mut() {
            video.width = Some(request.width).filter(|width| *width > 0);
            video.height = Some(request.height).filter(|height| *height > 0);
        }
        message
    } else if audio {
        let mut options = AudioOptions::default();
        options.mimetype = Some(request.mimetype.clone()).filter(|kind| !kind.is_empty());
        options.duration_seconds = Some(request.duration).filter(|seconds| *seconds > 0);
        options.ptt = Some(request.ptt);
        options.waveform = {
            use base64::Engine as _;
            base64::engine::general_purpose::STANDARD
                .decode(&request.waveform)
                .ok()
                .filter(|wave| !wave.is_empty())
        };
        options.context_info = context;
        audio_message(upload, options)
    } else {
        let mut options = DocumentOptions::default();
        options.caption = caption;
        options.mimetype = Some(request.mimetype.clone()).filter(|kind| !kind.is_empty());
        options.file_name = Some(request.file_name.clone()).filter(|name| !name.is_empty());
        options.title = options.file_name.clone();
        options.jpeg_thumbnail = thumb;
        options.context_info = context;
        document_message(upload, options)
    };
    // In a chat with disappearing messages, ours disappear too.
    let mut message = message;
    if expiration > 0 {
        use whatsapp_rust::wacore::proto_helpers::MessageExt as _;
        message.set_ephemeral_expiration(expiration);
    }
    let is_view_once = request.view_once && (photo || video || audio);
    if is_view_once {
        message = wrap_view_once(message, audio);
    }
    turn.come().await;
    // With the id its bubble already has, so the sent message replaces it.
    let send = whatsapp_rust::SendRequest::new(&to, message)
        .with_options(whatsapp_rust::SendOptions::default().with_message_id(message_id));
    let sent = client.send(send).await.map_err(|error| error.to_string())?;
    let mut input = super::sent_input(request.chat.clone(), &sent);
    // Our own photo, video or file needs no download: it is the file we sent
    // (view-once messages do not keep a viewable copy in the archive).
    if !is_view_once && let Input::Sent(message, _) = &mut input {
        let _ = std::fs::create_dir_all(folder);
        let name = match request.kind.as_str() {
            "image" => {
                let ext = image_extension(&request.mimetype, &request.path);
                format!("{}.{ext}", file_stem(&message.chat, &message.id))
            }
            _ => format!(
                "{}_{}",
                file_stem(&message.chat, &message.id),
                Path::new(&request.path)
                    .file_name()
                    .map(|name| name.to_string_lossy().into_owned())
                    .unwrap_or_else(|| "file".to_owned())
            ),
        };
        let copy = folder.join(name);
        let kept = match &voice_copy {
            // Our voice message is kept as it was sent, not as recorded.
            Some(ogg) => {
                let copy = copy.with_extension("ogg");
                std::fs::write(&copy, ogg).map(|()| copy)
            }
            None => std::fs::copy(&request.path, &copy).map(|_| copy),
        };
        if let Ok(copy) = kept {
            message.media_path = copy.to_string_lossy().into_owned();
        }
    }
    Ok(input)
}

fn image_extension(mimetype: &str, path: &str) -> &'static str {
    let mime = mimetype.split(';').next().unwrap_or("").trim();
    match mime.to_ascii_lowercase().as_str() {
        "image/png" => "png",
        "image/webp" => "webp",
        "image/gif" => "gif",
        "image/jpeg" | "image/jpg" => "jpg",
        _ => match Path::new(path)
            .extension()
            .and_then(|e| e.to_str())
            .map(|e| e.to_ascii_lowercase())
            .as_deref()
        {
            Some("png") => "png",
            Some("webp") => "webp",
            Some("gif") => "gif",
            _ => "jpg",
        },
    }
}

/// Marks a photo, video, or voice message as view-once and wraps it in the
/// WhatsApp protocol container (`view_once_message_v2` for photo/video,
/// `view_once_message_v2_extension` for voice messages).
pub(super) fn wrap_view_once(mut inner: wa::Message, audio: bool) -> wa::Message {
    use whatsapp_rust::waproto::protobuf::MessageField;
    if let Some(image) = inner.image_message.as_option_mut() {
        image.view_once = Some(true);
    }
    if let Some(video) = inner.video_message.as_option_mut() {
        video.view_once = Some(true);
    }
    if let Some(voice) = inner.audio_message.as_option_mut() {
        voice.view_once = Some(true);
    }
    let mut wrapper = wa::message::FutureProofMessage::default();
    wrapper.message = MessageField::some(inner);
    let mut outer = wa::Message::default();
    if audio {
        outer.view_once_message_v2_extension = MessageField::some(wrapper);
    } else {
        outer.view_once_message_v2 = MessageField::some(wrapper);
    }
    outer
}

/// The range WhatsApp checks before it archives a chat on the phone: the
/// chat's newest message.
pub(super) fn archive_range(
    jid: &Jid,
    newest: Option<(String, String, bool, i64)>,
) -> whatsapp_rust::SyncActionMessageRange {
    archive_range_through(jid, newest, 0)
}

/// Builds a `SyncActionMessageRange` carrying the newest message's key
/// (`remote_jid`, `id`, `from_me`, wire `participant`) and a floor timestamp
/// `through` so the phone's conflict resolver reliably applies `markChatAsRead`.
pub(super) fn archive_range_through(
    jid: &Jid,
    newest: Option<(String, String, bool, i64)>,
    through: i64,
) -> whatsapp_rust::SyncActionMessageRange {
    let Some((id, sender, from_me, ts)) = newest.filter(|newest| newest.3 > 0) else {
        let fallback = if through > 0 { through } else { now() };
        return whatsapp_rust::message_range(fallback, None, Vec::new());
    };
    let participant = (jid.is_group() && !from_me)
        .then(|| sender.parse::<Jid>().ok())
        .flatten();
    let key = whatsapp_rust::MessageId::new(&id)
        .ok()
        .and_then(|id| whatsapp_rust::MessageRef::new(jid, id, participant.as_ref(), from_me).ok());
    whatsapp_rust::message_range(through.max(ts), None, key.map(|key| (key, ts)))
}

/// A mute from the phone: `end` in milliseconds, -1 (or none) for ever.
pub(super) fn mute_until(muted: bool, end: Option<i64>) -> i64 {
    if !muted {
        return 0;
    }
    match end {
        Some(end) if end > 0 => seconds(end),
        _ => -1,
    }
}

/// A group's voice chat, said so or by why it didn't ring ("lightweight",
/// WhatsApp's own name for them).
fn is_voice_chat(record: &wa::CallLogRecord) -> bool {
    use wa::call_log_record::{CallType, SilenceReason};
    record.call_type == Some(CallType::VOICE_CHAT)
        || record.silence_reason == Some(SilenceReason::LIGHTWEIGHT)
}

fn call_with(id: String) -> CallWith {
    CallWith {
        id,
        name: String::new(),
    }
}

pub(super) fn call_result(result: Option<wa::call_log_record::CallResult>) -> &'static str {
    use wa::call_log_record::CallResult;
    match result {
        Some(CallResult::CONNECTED | CallResult::ACCEPTEDELSEWHERE | CallResult::ONGOING) => {
            "answered"
        }
        Some(CallResult::MISSED) => "missed",
        Some(CallResult::REJECTED) => "rejected",
        Some(CallResult::CANCELLED | CallResult::ABANDONED) => "cancelled",
        _ => "other",
    }
}

fn group_of(overview: whatsapp_rust::features::GroupOverview) -> Group {
    use whatsapp_rust::features::{GroupHierarchy, SubgroupKind};
    let (community, is_community, announcement) = match &overview.hierarchy {
        GroupHierarchy::Community => (String::new(), true, false),
        GroupHierarchy::Subgroup { parent, kind } => (
            parent.to_non_ad_string(),
            false,
            matches!(kind, SubgroupKind::Announcement),
        ),
        _ => (String::new(), false, false),
    };
    Group {
        id: overview.id.to_non_ad_string(),
        name: overview.subject.unwrap_or_default(),
        community,
        is_community,
        announcement,
    }
}

/// The largest profile picture taken (WhatsApp's full ones are well under).
const PICTURE_MAX_BYTES: u64 = 16 * 1024 * 1024;

fn picture_agent() -> &'static ureq::Agent {
    static AGENT: std::sync::OnceLock<ureq::Agent> = std::sync::OnceLock::new();
    AGENT.get_or_init(|| {
        super::link_preview::public_agent(
            ureq::Agent::config_builder()
                .timeout_global(Some(std::time::Duration::from_secs(30)))
                .max_redirects(0)
                .http_status_as_error(false)
                .build(),
        )
    })
}

/// Looks the picture up and saves it; `None` when there is none to see.
async fn fetch_picture(
    client: &Arc<Client>,
    id: &str,
    folder: &Path,
    what: Wanted,
) -> Result<Option<String>, String> {
    let full = matches!(what, Wanted::Full);
    use whatsapp_rust::{ProfilePictureRequest, ProfilePictureTarget, ProfilePictureType};
    let mut jid = id
        .parse::<Jid>()
        .map_err(|error| error.to_string())?
        .to_user_jid();
    if jid.is_lid()
        && let Ok(Some(entry)) = client.get_lid_pn_entry(&jid).await
        && let Ok(pn) = format!("{}@s.whatsapp.net", entry.phone_number).parse::<Jid>()
    {
        jid = pn;
    }
    let target = if jid.is_group() {
        ProfilePictureTarget::Group(&jid)
    } else {
        ProfilePictureTarget::Contact(&jid)
    };
    let size = if full {
        ProfilePictureType::Full
    } else {
        ProfilePictureType::Preview
    };
    let request = ProfilePictureRequest::new(target, size);
    let url = client
        .pictures()
        .lookup(request)
        .await
        .map_err(|error| error.to_string())?
        .into_found()
        .map(|picture| picture.url);
    let Some(url) = url else {
        return Ok(None);
    };
    // WhatsApp's server's address, but still bounded and SSRF-hardened:
    // only public HTTPS destinations (including every redirect hop), a
    // bounded timeout, and at most a picture's size.
    let bytes = tokio::task::spawn_blocking(move || {
        let agent = picture_agent();
        let mut current = url;
        for _ in 0..=5 {
            if !current
                .split_once("://")
                .is_some_and(|(scheme, _)| scheme.eq_ignore_ascii_case("https"))
                || !super::link_preview::resolves_public(&current)
            {
                return Err("blocked non-public picture URL".to_owned());
            }
            let mut response = agent
                .get(&current)
                .call()
                .map_err(|error| error.to_string())?;
            let status = response.status().as_u16();
            if matches!(status, 301 | 302 | 303 | 307 | 308) {
                let Some(location) = response
                    .headers()
                    .get("location")
                    .and_then(|v| v.to_str().ok())
                else {
                    return Err("redirect without location".to_owned());
                };
                current = super::link_preview::absolute(&current, location);
                continue;
            }
            if !(200..300).contains(&status) {
                return Err(format!("picture HTTP {status}"));
            }
            return response
                .body_mut()
                .with_config()
                .limit(PICTURE_MAX_BYTES)
                .read_to_vec()
                .map_err(|error| error.to_string());
        }
        Err("too many redirects fetching picture".to_owned())
    })
    .await
    .map_err(|error| error.to_string())??;
    if !crate::shape::known_and_bearable(&bytes, crate::shape::MOST_PIXELS) {
        return Err("the picture has too many pixels".to_owned());
    }
    std::fs::create_dir_all(folder).map_err(|error| error.to_string())?;
    let name = if full { "full" } else { "avatar" };
    let path = folder.join(format!("{}.jpg", file_stem(id, name)));
    let written = write_picture(&path, &bytes, what).map_err(|error| error.to_string())?;
    if written && matches!(what, Wanted::PreviewAgain) {
        // Another picture than the full one kept is of.
        let _ = std::fs::remove_file(folder.join(format!("{}.jpg", file_stem(id, "full"))));
    }
    Ok(Some(path.to_string_lossy().into_owned()))
}

/// Which of somebody's pictures is fetched.
#[derive(Clone, Copy)]
enum Wanted {
    /// The small one: there was none, or it is known to be another now.
    Preview,
    /// The same, looked up again after a while: mostly it is as it was.
    PreviewAgain,
    Full,
}

/// When its file was written tells the app that a picture is another than
/// before, and it is then drawn anew wherever it shows: a look whether there
/// is another, that finds the same, leaves the file alone. Whether it was
/// written.
fn write_picture(path: &Path, bytes: &[u8], what: Wanted) -> std::io::Result<bool> {
    if matches!(what, Wanted::PreviewAgain) && std::fs::read(path).is_ok_and(|kept| kept == bytes) {
        return Ok(false);
    }
    std::fs::write(path, bytes)?;
    Ok(true)
}

/// Resolves a private id (`@lid`) to its phone-number JID, checking the
/// library's local LID/PN cache first and falling back to a live usync query.
async fn resolve_lid_to_pn(client: &Client, lid: &Jid) -> Option<Jid> {
    let lid = lid.to_user_jid();
    if !lid.is_lid() {
        return None;
    }
    if let Ok(Some(entry)) = client.get_lid_pn_entry(&lid).await
        && let Ok(pn) = format!("{}@s.whatsapp.net", entry.phone_number).parse::<Jid>()
    {
        return Some(pn);
    }
    if let Ok(Ok(found)) = tokio::time::timeout(
        std::time::Duration::from_secs(15),
        client.contacts().get_user_info(std::slice::from_ref(&lid)),
    )
    .await
    {
        for info in found.into_values() {
            if let Some(pn) = info.pn_jid {
                let pn = pn.to_user_jid();
                if pn.is_pn() {
                    return Some(pn);
                }
            }
        }
    }
    None
}

#[derive(Debug, Clone, Default, PartialEq, Eq)]
struct BusinessUsyncInfo {
    is_business: bool,
    name: Option<String>,
    verified: bool,
}

/// Queries WhatsApp's `<usync>` business subprotocol via whatsapp-rust's typed
/// query API, reading both the decoded `VerifiedName` display name and its
/// `verified_level` (`VerifiedLevel::High` = Official / Meta Verified badge).
async fn fetch_business_usync(
    client: &Client,
    jids: &[Jid],
) -> Result<std::collections::HashMap<Jid, BusinessUsyncInfo>, String> {
    use std::time::Duration;
    use whatsapp_rust::usync::{UsyncContext, UsyncMode, UsyncProtocol, UsyncQuery, UsyncUser};

    if jids.is_empty() {
        return Ok(std::collections::HashMap::new());
    }
    let users: Vec<UsyncUser> = jids
        .iter()
        .map(|jid| UsyncUser::from_jid(jid.to_user_jid()))
        .collect();
    let query = UsyncQuery::new(
        UsyncMode::Full,
        UsyncContext::Background,
        vec![UsyncProtocol::BusinessVerifiedName],
        users,
    )
    .map_err(|error| error.to_string())?;
    let response = tokio::time::timeout(Duration::from_secs(15), client.query_usync(query))
        .await
        .map_err(|_| "business usync timed out".to_owned())?
        .map_err(|error| error.to_string())?;
    Ok(business_usync_from_response(response))
}

fn ids_of(jids: &[Jid]) -> Vec<String> {
    jids.iter().map(Jid::to_non_ad_string).collect()
}

fn business_usync_from_response(
    response: whatsapp_rust::usync::UsyncResponse,
) -> std::collections::HashMap<Jid, BusinessUsyncInfo> {
    use whatsapp_rust::VerifiedLevel;
    use whatsapp_rust::usync::{UsyncOutcome, UsyncProtocolResult};

    let mut found = std::collections::HashMap::new();
    for user in response.users {
        let Some(jid) = user.id.map(|jid| jid.to_user_jid()) else {
            continue;
        };
        let mut info = BusinessUsyncInfo::default();
        for protocol in user.protocols {
            if let UsyncProtocolResult::Business(UsyncOutcome::Value(business)) = protocol {
                info.is_business = true;
                if let Some(verified) = business.verified_name {
                    info.verified = verified.verified_level == Some(VerifiedLevel::High);
                    info.name = verified
                        .name
                        .map(|name| name.trim().to_owned())
                        .filter(|name| !name.is_empty());
                }
            }
        }
        found.insert(jid, info);
    }
    found
}

/// A business account's verified name, verification status, and profile
/// (description, category, websites, email, address); `Ok(None)` when the
/// server confirmed a non-business account, `Err(())` on network/timeout error.
async fn fetch_business(client: &Client, jid: &Jid) -> Result<Option<Business>, ()> {
    use std::time::Duration;
    let jid = jid.to_user_jid();
    let usync_fut = async {
        let mut found = fetch_business_usync(client, std::slice::from_ref(&jid))
            .await
            .map_err(|_| ())?;
        Ok(found.remove(&jid).or_else(|| found.into_values().next()))
    };
    let profile_fut = async {
        tokio::time::timeout(Duration::from_secs(15), client.get_business_profile(&jid))
            .await
            .ok()
            .and_then(Result::ok)
            .flatten()
    };
    fetch_business_parallel(usync_fut, profile_fut).await
}

/// Runs the business usync and profile queries together so a business card
/// lands in one round trip, while dropping the profile wait immediately when
/// usync confirms a non-business account.
async fn fetch_business_parallel<U, P>(usync_fut: U, profile_fut: P) -> Result<Option<Business>, ()>
where
    U: std::future::Future<Output = Result<Option<BusinessUsyncInfo>, ()>>,
    P: std::future::Future<Output = Option<whatsapp_rust::BusinessProfile>>,
{
    tokio::pin!(usync_fut);
    tokio::pin!(profile_fut);
    let (user, profile) = tokio::select! {
        usync = &mut usync_fut => {
            let Some(user) = usync? else {
                return Ok(None);
            };
            if !user.is_business {
                return Ok(None);
            }
            let profile = profile_fut.await;
            (user, profile)
        }
        profile = &mut profile_fut => {
            let Some(user) = usync_fut.await? else {
                return Ok(None);
            };
            if !user.is_business {
                return Ok(None);
            }
            (user, profile)
        }
    };
    let mut business = Business {
        name: user.name.unwrap_or_default(),
        verified: user.verified,
        ..Business::default()
    };
    if let Some(profile) = profile {
        business.description = profile.description;
        business.websites = profile.website;
        business.email = profile.email.unwrap_or_default();
        business.address = profile.address.unwrap_or_default();
        business.category = profile
            .categories
            .first()
            .map(|category| category.name.clone())
            .unwrap_or_default();
        business.hours = map_business_hours(&profile.business_hours);
    }
    Ok(Some(business))
}

fn map_business_hours(hours: &whatsapp_rust::BusinessHours) -> Option<BusinessHours> {
    use whatsapp_rust::{BusinessHourMode, DayOfWeek};
    let configs = hours.business_config.as_ref()?;
    if configs.is_empty() {
        return None;
    }
    let entries: Vec<BusinessHourEntry> = configs
        .iter()
        .filter_map(|cfg| {
            let day = match &cfg.day_of_week {
                DayOfWeek::Sunday => "sun",
                DayOfWeek::Monday => "mon",
                DayOfWeek::Tuesday => "tue",
                DayOfWeek::Wednesday => "wed",
                DayOfWeek::Thursday => "thu",
                DayOfWeek::Friday => "fri",
                DayOfWeek::Saturday => "sat",
                DayOfWeek::Other(_) => return None,
            };
            let mode = match &cfg.mode {
                BusinessHourMode::Open24H => "open_24h",
                BusinessHourMode::SpecificHours => "specific_hours",
                BusinessHourMode::AppointmentOnly => "appointment_only",
                BusinessHourMode::Other(_) => return None,
            };
            Some(BusinessHourEntry {
                day: day.to_owned(),
                mode: mode.to_owned(),
                open: cfg.open_time,
                close: cfg.close_time,
            })
        })
        .collect();
    if entries.is_empty() {
        return None;
    }
    Some(BusinessHours {
        timezone: hours.timezone.clone().unwrap_or_default(),
        entries,
    })
}

/// What a chat says when its disappearing messages change, as WhatsApp
/// words it ("Ada turned on disappearing messages. New messages will
/// disappear from this chat 24 hours after they're sent, except when kept.").
pub(super) fn disappearing_words(who: &str, seconds: u32) -> String {
    if seconds == 0 {
        return format!("{who} turned off disappearing messages.");
    }
    let lasting = match seconds {
        86_400 => "24 hours".to_owned(),
        604_800 => "7 days".to_owned(),
        7_776_000 => "90 days".to_owned(),
        _ if seconds.is_multiple_of(86_400) => format!("{} days", seconds / 86_400),
        _ if seconds.is_multiple_of(3_600) => format!("{} hours", seconds / 3_600),
        _ => format!("{} minutes", (seconds / 60).max(1)),
    };
    format!(
        "{who} turned on disappearing messages. New messages will disappear from this chat {lasting} after they're sent, except when kept."
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_picture_looked_up_again_is_written_only_when_it_is_another() {
        let path = std::env::temp_dir().join(format!("winzap-face-{}.jpg", std::process::id()));
        let long_ago =
            std::time::SystemTime::UNIX_EPOCH + std::time::Duration::from_secs(1_000_000_000);
        let written = |bytes: &[u8], what: Wanted| {
            std::fs::write(&path, b"one").unwrap();
            let file = std::fs::File::options().write(true).open(&path).unwrap();
            file.set_modified(long_ago).unwrap();
            drop(file);
            write_picture(&path, bytes, what).unwrap();
            assert_eq!(std::fs::read(&path).unwrap(), bytes);
            std::fs::metadata(&path).unwrap().modified().unwrap() != long_ago
        };
        assert!(!written(b"one", Wanted::PreviewAgain));
        assert!(written(b"two", Wanted::PreviewAgain));
        // Known to have been changed, taken away and put back, say; and the
        // full one is kept by its file's age.
        assert!(written(b"one", Wanted::Preview));
        assert!(written(b"one", Wanted::Full));
        let _ = std::fs::remove_file(&path);
    }

    const ME: &str = "905550000001@s.whatsapp.net";
    const ME_LID: &str = "100000000000001@lid";

    fn engine() -> (
        Engine,
        std::sync::Arc<std::sync::Mutex<Vec<serde_json::Value>>>,
    ) {
        let store = crate::store::Store::open(Path::new(":memory:")).unwrap();
        let (inputs, _) = tokio::sync::mpsc::unbounded_channel();
        let (urgent, _) = tokio::sync::mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let said = std::sync::Arc::new(std::sync::Mutex::new(Vec::new()));
        let heard = said.clone();
        let emit = crate::engine::Emitter::new(move |event| {
            heard
                .lock()
                .unwrap()
                .push(serde_json::from_str(event).unwrap());
        });
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        engine.me = Some(ME.to_owned());
        engine.me_lid = Some(ME_LID.to_owned());
        (engine, said)
    }

    #[test]
    fn our_own_picture_changed_under_our_private_id_is_still_ours() {
        let (mut engine, said) = engine();
        engine.store.set_avatar(ME, "old.jpg").unwrap();
        let update = wa_events::PictureUpdate::builder()
            .jid(ME_LID.parse().unwrap())
            .timestamp(whatsapp_rust::wacore::time::from_secs(1_766_847_151).unwrap())
            .removed(true)
            .build();
        engine.picture_changed(&update);
        let said = said.lock().unwrap();
        assert_eq!(said.last().unwrap()["type"], "avatar");
        assert_eq!(said.last().unwrap()["id"], ME);
        assert_eq!(engine.store.avatar(ME).unwrap().0, "");
    }

    #[test]
    fn abouts_are_asked_ahead_for_each_person_once_the_chats_first() {
        let persons = ["a@s.whatsapp.net", "b@s.whatsapp.net"];
        let members = [
            "b@s.whatsapp.net",
            "c@lid",
            "a@s.whatsapp.net",
            "d@s.whatsapp.net",
        ];
        assert_eq!(
            people_ahead(persons.into_iter(), members.into_iter(), 10),
            [
                "a@s.whatsapp.net",
                "b@s.whatsapp.net",
                "c@lid",
                "d@s.whatsapp.net"
            ]
        );
        // The newest chats' people, as many as allowed.
        assert_eq!(
            people_ahead(persons.into_iter(), members.into_iter(), 3),
            ["a@s.whatsapp.net", "b@s.whatsapp.net", "c@lid"]
        );
    }

    #[test]
    fn a_timer_change_reads_as_whatsapp_words_it() {
        assert_eq!(
            disappearing_words("Ada", 86_400),
            "Ada turned on disappearing messages. New messages will disappear from this chat 24 hours after they're sent, except when kept."
        );
        assert!(disappearing_words("You", 7_776_000).contains(" 90 days after "));
        assert!(disappearing_words("You", 3 * 86_400).contains(" 3 days after "));
        assert_eq!(
            disappearing_words("You", 0),
            "You turned off disappearing messages."
        );
    }

    fn media_request(kind: &str, path: &str, extra: serde_json::Value) -> MediaRequest {
        let mut json = serde_json::json!({
            "chat": "1@s.whatsapp.net", "kind": kind, "path": path, "caption": " hi ",
            "mimetype": "", "file_name": "", "width": 0, "height": 0, "thumb": "",
            "reply_to": null,
        });
        json.as_object_mut()
            .unwrap()
            .extend(extra.as_object().unwrap().clone());
        serde_json::from_value(json).unwrap()
    }

    #[test]
    fn a_photo_video_or_file_shows_while_it_uploads() {
        let dir = std::env::temp_dir().join(format!("winzap-pending-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let file = dir.join("a.pdf");
        std::fs::write(&file, [7u8; 10]).unwrap();
        let path = file.to_string_lossy().into_owned();

        let photo = media_request(
            "image",
            &path,
            serde_json::json!({"width": 800, "height": 600}),
        );
        let shown = pending_media(&photo, None, "ID1").unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.caption.as_str()),
            ("image", "hi")
        );
        assert_eq!((shown.width, shown.height), (800, 600));
        assert_eq!((shown.id.as_str(), shown.status), ("ID1", 0));
        assert!(shown.pending && shown.from_me);
        assert_eq!(shown.media_path, path);

        let gif = media_request(
            "video",
            &path,
            serde_json::json!({"gif": true, "duration": 3}),
        );
        let shown = pending_media(&gif, None, "ID2").unwrap();
        assert_eq!(shown.kind, "video");
        assert!(shown.gif);
        assert_eq!((shown.duration, shown.file_size), (3, 10));

        let document = media_request("document", &path, serde_json::json!({"file_name": "a.pdf"}));
        let shown = pending_media(&document, None, "ID3").unwrap();
        assert_eq!(shown.kind, "document");
        assert_eq!(shown.file_name, "a.pdf");

        // A voice message, for when it can't be sent yet.
        let voice = media_request(
            "audio",
            &path,
            serde_json::json!({"ptt": true, "duration": 4}),
        );
        let shown = pending_media(&voice, None, "ID4").unwrap();
        assert_eq!((shown.duration, shown.pending), (4, true));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn upload_progress_counts_what_the_upload_reads() {
        use std::io::Read as _;
        use std::sync::Mutex;
        use whatsapp_rust::wacore::upload::UploadSource as _;
        let seen = Arc::new(Mutex::new(Vec::new()));
        let source = ProgressSource {
            data: Arc::new(vec![0u8; 1000]),
            progress: {
                let seen = Arc::clone(&seen);
                Arc::new(move |percent| seen.lock().unwrap().push(percent))
            },
            last: Arc::new(std::sync::atomic::AtomicU8::new(u8::MAX)),
        };
        let mut reader = source.reader_from(0).unwrap();
        let mut buffer = [0u8; 250];
        while reader.read(&mut buffer).unwrap() > 0 {}
        // Each step once; never 100 (the send finishes it).
        assert_eq!(*seen.lock().unwrap(), vec![25, 50, 75, 99]);
        // A retry resuming from the middle reads only the rest.
        let mut rest = Vec::new();
        source
            .reader_from(600)
            .unwrap()
            .read_to_end(&mut rest)
            .unwrap();
        assert_eq!(rest.len(), 400);
    }

    #[test]
    fn mutes_from_the_phone() {
        assert_eq!(mute_until(false, Some(5_000)), 0);
        assert_eq!(mute_until(true, None), -1);
        assert_eq!(mute_until(true, Some(-1)), -1);
        assert_eq!(mute_until(true, Some(1_700_000_000_000)), 1_700_000_000);
    }

    #[test]
    fn call_results() {
        use wa::call_log_record::CallResult;
        assert_eq!(call_result(Some(CallResult::MISSED)), "missed");
        assert_eq!(call_result(Some(CallResult::CONNECTED)), "answered");
        assert_eq!(call_result(None), "other");
    }

    #[test]
    fn a_voice_chat_in_the_phones_call_history() {
        use wa::call_log_record::{CallType, SilenceReason};
        let mut record = wa::CallLogRecord::default();
        assert!(!is_voice_chat(&record));
        record.call_type = Some(CallType::REGULAR);
        record.silence_reason = Some(SilenceReason::PRIVACY);
        assert!(!is_voice_chat(&record));
        record.silence_reason = Some(SilenceReason::LIGHTWEIGHT);
        assert!(is_voice_chat(&record));
        record.silence_reason = None;
        record.call_type = Some(CallType::VOICE_CHAT);
        assert!(is_voice_chat(&record));
    }

    #[test]
    fn an_archive_names_the_newest_message() {
        let jid: Jid = "1@g.us".parse().unwrap();
        let range = archive_range(
            &jid,
            Some(("ABC".into(), "5@s.whatsapp.net".into(), false, 100)),
        );
        assert_eq!(range.last_message_timestamp, Some(100));
        assert_eq!(range.messages.len(), 1);
        let empty = archive_range(&jid, None);
        assert!(empty.messages.is_empty());
    }

    #[test]
    fn wrap_view_once_uses_whatsapp_v2_and_extension_wrappers() {
        use whatsapp_rust::waproto::protobuf::MessageField;

        let mut photo = wa::Message::default();
        photo.image_message = MessageField::some(wa::message::ImageMessage::default());
        let wrapped_photo = wrap_view_once(photo, false);
        assert!(wrapped_photo.view_once_message_v2.is_set());
        assert!(!wrapped_photo.view_once_message_v2_extension.is_set());
        assert!(super::super::content::is_view_once(&wrapped_photo));
        let shown = super::super::content::content(&wrapped_photo).unwrap();
        assert_eq!(shown.kind, "view_once");

        let mut voice = wa::Message::default();
        voice.audio_message = MessageField::some(wa::message::AudioMessage::default());
        let wrapped_voice = wrap_view_once(voice, true);
        assert!(wrapped_voice.view_once_message_v2_extension.is_set());
        assert!(!wrapped_voice.view_once_message_v2.is_set());
        assert!(super::super::content::is_view_once(&wrapped_voice));
    }

    #[test]
    fn parse_business_usync_reads_verified_level_and_certificate_name() {
        use whatsapp_rust::NodeBuilder;
        use whatsapp_rust::waproto::protobuf::Message as _;

        let amazon_jid: Jid = "905551110000@s.whatsapp.net".parse().unwrap();
        let smb_jid: Jid = "905551112233@s.whatsapp.net".parse().unwrap();
        let empty_biz_jid: Jid = "905552223344@s.whatsapp.net".parse().unwrap();
        let personal_jid: Jid = "905553334455@s.whatsapp.net".parse().unwrap();

        let mut details = wa::verified_name_certificate::Details::default();
        details.serial = Some(42);
        details.issuer = Some("ent:wa".to_owned());
        details.verified_name = Some("Amazon".to_owned());
        let mut cert = wa::VerifiedNameCertificate::default();
        cert.details = Some(details.encode_to_vec());

        let mut smb_details = wa::verified_name_certificate::Details::default();
        smb_details.serial = Some(99);
        smb_details.issuer = Some("smb:wa".to_owned());
        smb_details.verified_name = Some("Local Cafe".to_owned());
        let mut smb_cert = wa::VerifiedNameCertificate::default();
        smb_cert.details = Some(smb_details.encode_to_vec());

        let response = NodeBuilder::new("iq")
            .attr("type", "result")
            .children([NodeBuilder::new("usync")
                .children([NodeBuilder::new("list")
                    .children([
                        NodeBuilder::new("user")
                            .attr("jid", amazon_jid.clone())
                            .children([NodeBuilder::new("business")
                                .children([NodeBuilder::new("verified_name")
                                    .attr("v", "1")
                                    .attr("verified_level", "high")
                                    .bytes(cert.encode_to_vec())
                                    .build()])
                                .build()])
                            .build(),
                        NodeBuilder::new("user")
                            .attr("jid", smb_jid.clone())
                            .children([NodeBuilder::new("business")
                                .children([NodeBuilder::new("verified_name")
                                    .attr("v", "1")
                                    .attr("verified_level", "unknown")
                                    .bytes(smb_cert.encode_to_vec())
                                    .build()])
                                .build()])
                            .build(),
                        NodeBuilder::new("user")
                            .attr("jid", empty_biz_jid.clone())
                            .children([NodeBuilder::new("business").build()])
                            .build(),
                        NodeBuilder::new("user")
                            .attr("jid", personal_jid.clone())
                            .build(),
                    ])
                    .build()])
                .build()])
            .build();

        use whatsapp_rust::usync::{UsyncContext, UsyncMode, UsyncProtocol, UsyncQuery, UsyncUser};
        use whatsapp_rust::wacore::iq::spec::IqSpec as _;
        use whatsapp_rust::wacore::iq::usync::UsyncQuerySpec;

        let spec = UsyncQuerySpec::new(
            UsyncQuery::new(
                UsyncMode::Full,
                UsyncContext::Background,
                vec![UsyncProtocol::BusinessVerifiedName],
                vec![UsyncUser::from_jid(amazon_jid.clone())],
            )
            .unwrap(),
            "test-sid",
        )
        .unwrap();
        let parsed =
            business_usync_from_response(spec.parse_response(&response.as_node_ref()).unwrap());
        assert_eq!(
            parsed.get(&amazon_jid),
            Some(&BusinessUsyncInfo {
                is_business: true,
                name: Some("Amazon".to_owned()),
                verified: true,
            })
        );
        assert_eq!(
            parsed.get(&smb_jid),
            Some(&BusinessUsyncInfo {
                is_business: true,
                name: Some("Local Cafe".to_owned()),
                verified: false,
            })
        );
        assert_eq!(
            parsed.get(&empty_biz_jid),
            Some(&BusinessUsyncInfo {
                is_business: true,
                name: None,
                verified: false,
            })
        );
        assert_eq!(
            parsed.get(&personal_jid),
            Some(&BusinessUsyncInfo {
                is_business: false,
                name: None,
                verified: false,
            })
        );
    }

    #[test]
    fn map_business_hours_maps_modes_and_skips_empty() {
        use whatsapp_rust::{BusinessHourMode, BusinessHoursConfig, DayOfWeek};

        let empty = whatsapp_rust::BusinessHours::default();
        assert_eq!(map_business_hours(&empty), None);

        let mut raw = whatsapp_rust::BusinessHours::default();
        raw.timezone = Some("Europe/Istanbul".to_owned());
        raw.business_config = Some(vec![
            BusinessHoursConfig::with_hours(
                DayOfWeek::Monday,
                BusinessHourMode::SpecificHours,
                540,
                1080,
            ),
            BusinessHoursConfig::new(DayOfWeek::Saturday, BusinessHourMode::Open24H),
            BusinessHoursConfig::new(DayOfWeek::Sunday, BusinessHourMode::AppointmentOnly),
        ]);
        let mapped = map_business_hours(&raw).unwrap();
        assert_eq!(mapped.timezone, "Europe/Istanbul");
        assert_eq!(mapped.entries.len(), 3);
        assert_eq!(
            mapped.entries[0],
            BusinessHourEntry {
                day: "mon".to_owned(),
                mode: "specific_hours".to_owned(),
                open: Some(540),
                close: Some(1080),
            }
        );
        assert_eq!(mapped.entries[1].mode, "open_24h");
        assert_eq!(mapped.entries[2].mode, "appointment_only");
    }

    #[test]
    fn a_group_never_looked_at_shows_who_the_rosters_have_in_it() {
        let store = crate::store::Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = tokio::sync::mpsc::unbounded_channel();
        let (urgent, _) = tokio::sync::mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let emit = crate::engine::Emitter::new(|_| {});
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        let (us, ada, bora) = (
            "905551112233@s.whatsapp.net",
            "905551112244@s.whatsapp.net",
            "905551112255@s.whatsapp.net",
        );
        engine.me = Some(us.to_owned());
        engine.store.set_contact(ada, Some("Ada")).unwrap();
        let people = [bora, ada, us].map(str::to_owned).to_vec();
        engine.rosters = Some([("7@g.us".to_owned(), ("Picnic".to_owned(), people))].into());
        let details = |chat: &str| {
            let mut details = engine.base_details(chat);
            engine.with_kept_details(&mut details);
            details
        };
        let group = details("7@g.us");
        let ids: Vec<&str> = group.members.iter().map(|one| one.id.as_str()).collect();
        assert_eq!(ids, [us, ada, bora]);
        assert!(!group.complete);
        assert_eq!(group.subtitle, "Group · 3 members");
        assert!(details("8@g.us").members.is_empty());
    }

    #[test]
    fn non_pn_person_chats_never_render_as_phone_numbers_and_resolve_hosted_aliases() {
        let store = crate::store::Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = tokio::sync::mpsc::unbounded_channel();
        let (urgent, _) = tokio::sync::mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(9);
        let emit = crate::engine::Emitter::new(|_| {});
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);

        assert_eq!(
            engine.base_details("905551112233@s.whatsapp.net").subtitle,
            "+905551112233"
        );
        assert_eq!(engine.base_details("100000000000001@lid").subtitle, "");
        assert_eq!(
            engine.base_details("100000000000001@hosted.lid").subtitle,
            ""
        );
        assert_eq!(engine.base_details("123456@bot").subtitle, "");

        let hosted_lid: Jid = "100000000000001:99@hosted.lid".parse().unwrap();
        let hosted_pn: Jid = "905551112233:99@hosted".parse().unwrap();
        let lid: Jid = "100000000000001@lid".parse().unwrap();
        let pn: Jid = "905551112233@s.whatsapp.net".parse().unwrap();

        assert_eq!(engine.chat_id(&hosted_lid), "100000000000001@lid");
        assert_eq!(engine.chat_id(&hosted_pn), "905551112233@s.whatsapp.net");

        engine
            .store
            .touch_chat("100000000000001@hosted.lid", Some("Sample Biz"), 10, 1)
            .unwrap();
        engine
            .store
            .set_name("100000000000001@hosted.lid", "Sample Biz")
            .unwrap();
        engine.aliases_resolved(vec![(hosted_lid.clone(), hosted_pn.clone())]);

        assert_eq!(engine.chat_id(&hosted_lid), "905551112233@s.whatsapp.net");
        assert_eq!(engine.chat_id(&lid), "905551112233@s.whatsapp.net");
        assert_eq!(
            engine.store.alias("100000000000001@lid").as_deref(),
            Some("905551112233@s.whatsapp.net")
        );
        assert!(!engine.store.has_chat("100000000000001@hosted.lid"));
        assert!(engine.store.has_chat(&pn.to_non_ad_string()));
        assert_eq!(
            engine.store.name(&pn.to_non_ad_string()).as_deref(),
            Some("Sample Biz")
        );
    }

    #[test]
    fn details_fetched_merges_business_and_username_in_either_order() {
        use std::sync::{Arc, Mutex};

        let rt = tokio::runtime::Builder::new_current_thread()
            .enable_time()
            .build()
            .unwrap();
        let _guard = rt.enter();

        let store = crate::store::Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = tokio::sync::mpsc::unbounded_channel();
        let (urgent, _) = tokio::sync::mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(11);
        let events: Arc<Mutex<Vec<String>>> = Arc::new(Mutex::new(Vec::new()));
        let sink = events.clone();
        let emit = crate::engine::Emitter::new(move |json| {
            sink.lock().unwrap().push(json.to_owned());
        });
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);

        // Chat A: business arrives first, then empty username (no-op), then a handle, then handle cleared.
        let chat_a = "905551112233@s.whatsapp.net";
        let biz = Business {
            name: "Example Shop".to_owned(),
            verified: true,
            category: "Retail".to_owned(),
            description: "Open daily".to_owned(),
            ..Business::default()
        };
        engine.details_fetched(
            chat_a.to_owned(),
            DetailsExtra {
                business: Some(biz.clone()),
                business_checked: true,
                ..DetailsExtra::default()
            },
            true,
        );
        let emitted_after_biz = events.lock().unwrap().len();
        assert!(emitted_after_biz > 0);

        engine.details_fetched(
            chat_a.to_owned(),
            DetailsExtra {
                username: None,
                username_checked: true,
                ..DetailsExtra::default()
            },
            true,
        );
        assert_eq!(events.lock().unwrap().len(), emitted_after_biz);

        engine.details_fetched(
            chat_a.to_owned(),
            DetailsExtra {
                username: Some("exampleshop".to_owned()),
                username_checked: true,
                ..DetailsExtra::default()
            },
            true,
        );
        let mut details_a = engine.base_details(chat_a);
        engine.with_kept_details(&mut details_a);
        assert_eq!(details_a.username, "exampleshop");
        assert_eq!(details_a.business.as_ref(), Some(&biz));
        assert!(details_a.verified);

        engine.details_fetched(
            chat_a.to_owned(),
            DetailsExtra {
                username: None,
                username_checked: true,
                ..DetailsExtra::default()
            },
            true,
        );
        let mut details_a = engine.base_details(chat_a);
        engine.with_kept_details(&mut details_a);
        assert_eq!(details_a.username, "");
        assert_eq!(details_a.business.as_ref(), Some(&biz));
        assert!(details_a.verified);

        // Chat B: empty username arriving before business check must not persist premature details.
        let chat_b = "905551112244@s.whatsapp.net";
        engine.details_fetched(
            chat_b.to_owned(),
            DetailsExtra {
                username: None,
                username_checked: true,
                ..DetailsExtra::default()
            },
            true,
        );
        assert!(engine.store.chat_details(chat_b).is_none());

        // Chat C: non-empty username arrives first, then business arrives and keeps the handle.
        let chat_c = "905551112255@s.whatsapp.net";
        engine.details_fetched(
            chat_c.to_owned(),
            DetailsExtra {
                username: Some("bakery".to_owned()),
                username_checked: true,
                ..DetailsExtra::default()
            },
            true,
        );
        engine.details_fetched(
            chat_c.to_owned(),
            DetailsExtra {
                business: Some(biz.clone()),
                business_checked: true,
                ..DetailsExtra::default()
            },
            true,
        );
        let mut details_c = engine.base_details(chat_c);
        engine.with_kept_details(&mut details_c);
        assert_eq!(details_c.username, "bakery");
        assert_eq!(details_c.business.as_ref(), Some(&biz));
        assert!(details_c.verified);
    }

    #[test]
    fn fetch_business_parallel_skips_profile_for_non_business_and_combines_in_either_order() {
        let rt = tokio::runtime::Builder::new_current_thread()
            .build()
            .unwrap();
        rt.block_on(async {
            // Non-business: returns immediately without waiting on a stalled profile query.
            let non_biz = fetch_business_parallel(
                async {
                    Ok(Some(BusinessUsyncInfo {
                        is_business: false,
                        name: None,
                        verified: false,
                    }))
                },
                std::future::pending(),
            )
            .await;
            assert_eq!(non_biz, Ok(None));

            let sample_profile = || {
                let mut profile = whatsapp_rust::BusinessProfile::default();
                profile.description = "Fresh coffee".to_owned();
                profile.email = Some("hello@example.test".to_owned());
                profile.website = vec!["https://example.test".to_owned()];
                profile
            };

            // Profile finishes before usync.
            let profile_first = fetch_business_parallel(
                async {
                    tokio::task::yield_now().await;
                    Ok(Some(BusinessUsyncInfo {
                        is_business: true,
                        name: Some("Cafe Test".to_owned()),
                        verified: true,
                    }))
                },
                async { Some(sample_profile()) },
            )
            .await
            .unwrap()
            .unwrap();
            assert_eq!(profile_first.name, "Cafe Test");
            assert!(profile_first.verified);
            assert_eq!(profile_first.description, "Fresh coffee");
            assert_eq!(profile_first.email, "hello@example.test");
            assert_eq!(profile_first.websites, vec!["https://example.test"]);

            // Usync finishes before profile.
            let usync_first = fetch_business_parallel(
                async {
                    Ok(Some(BusinessUsyncInfo {
                        is_business: true,
                        name: Some("Cafe Test".to_owned()),
                        verified: false,
                    }))
                },
                async {
                    tokio::task::yield_now().await;
                    Some(sample_profile())
                },
            )
            .await
            .unwrap()
            .unwrap();
            assert_eq!(usync_first.name, "Cafe Test");
            assert!(!usync_first.verified);
            assert_eq!(usync_first.description, "Fresh coffee");
        });
    }
}
