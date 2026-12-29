//! What a group's admins can do from its info, as in WhatsApp: make others
//! admins or not, remove them, share the invite link, change the group's
//! settings, name and description; and what any member can do: set their
//! own tag in the group.

use super::*;
use whatsapp_rust::{
    GroupDescription, GroupSubject, MemberAddMode, MembershipApprovalMode, PreviousDescription,
};

/// A group an invite link leads to.
#[derive(Debug)]
pub(super) struct InviteGroup {
    pub id: Jid,
    pub name: String,
    pub description: String,
    pub size: u32,
}

/// One pending request to join a group, as the info pane lists it.
#[derive(Debug, Clone, Serialize)]
pub(super) struct JoinRequestEntry {
    pub id: String,
    pub jid: String,
    pub name: String,
    pub ts: i64,
}

impl Engine {
    /// `action` on one member: `remove`, `promote` (make admin) or `demote`
    /// (dismiss as admin). `member` is their id as the group lists them.
    pub(super) fn group_member(&mut self, chat: String, member: String, action: String) {
        let (Some(client), Ok(group), Ok(person)) = (
            self.client.clone(),
            chat.parse::<Jid>(),
            member.parse::<Jid>(),
        ) else {
            return self.error("Not connected to WhatsApp");
        };
        let name = self.name_of(&self.chat_id(&person));
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let people = [person];
            let groups = client.groups();
            let result = match action.as_str() {
                "remove" => groups.remove_participants(&group, &people).await,
                "promote" => groups.promote_participants(&group, &people).await,
                "demote" => groups.demote_participants(&group, &people).await,
                _ => return,
            };
            let input = match result {
                Ok(results) if results.iter().all(|result| result.is_ok()) => {
                    let _ = inputs.send(Input::Notice(match action.as_str() {
                        "remove" => format!("{name} removed"),
                        "promote" => format!("{name} is now an admin"),
                        _ => format!("{name} is no longer an admin"),
                    }));
                    Input::DetailsRefresh(chat)
                }
                Ok(_) => Input::Error(format!(
                    "WhatsApp didn't let you change {name} in this group"
                )),
                Err(error) => {
                    Input::Error(format!("Couldn't change {name} in this group: {error}"))
                }
            };
            let _ = inputs.send(input);
        });
    }

    /// The group's invite link; with `reset`, a new one (the old one stops
    /// working). Answered with an `invite_link` event.
    /// What an invite link leads to, asked of the server without joining.
    pub(super) fn invite_info(&mut self, code: String) {
        let Some(client) = self.client.clone() else {
            return self.invite_info_found(&code, Err("Not connected to WhatsApp".to_owned()));
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let found = client
                .groups()
                .get_invite_info(&code)
                .await
                .map(|group| InviteGroup {
                    size: group
                        .participant_count
                        .unwrap_or(group.participants.len() as u32),
                    id: group.id,
                    name: group.subject.unwrap_or_default(),
                    description: group.description.unwrap_or_default(),
                })
                .map_err(|error| error.to_string());
            let _ = inputs.send(Input::InviteInfo { code, found });
        });
    }

    pub(super) fn invite_info_found(&mut self, code: &str, found: Result<InviteGroup, String>) {
        match found {
            Ok(group) => {
                let id = self.chat_id(&group.id);
                // In it already: among the groups we are in, as last fetched.
                let member = self
                    .rosters
                    .as_ref()
                    .is_some_and(|rosters| rosters.contains_key(&id));
                self.emit.emit(&Event::InviteInfo {
                    code,
                    id: &id,
                    name: &group.name,
                    description: &group.description,
                    size: group.size,
                    member,
                    error: "",
                });
            }
            Err(error) => {
                log::info!("invite link not read: {error}");
                self.emit.emit(&Event::InviteInfo {
                    code,
                    id: "",
                    name: "",
                    description: "",
                    size: 0,
                    member: false,
                    error: if error.contains("Not connected") {
                        "Not connected to WhatsApp"
                    } else {
                        "This invite link isn't valid or was reset"
                    },
                });
            }
        }
    }

    /// Joins a group by its invite link.
    pub(super) fn join_group(&mut self, code: String) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            use whatsapp_rust::wacore::iq::groups::JoinGroupResult;
            let input = match client.groups().join_with_invite_code(&code).await {
                Ok(JoinGroupResult::Joined(jid)) => Input::GroupJoined {
                    id: jid.to_non_ad_string(),
                    pending: false,
                },
                Ok(JoinGroupResult::PendingApproval(jid)) => Input::GroupJoined {
                    id: jid.to_non_ad_string(),
                    pending: true,
                },
                Err(error) => Input::Error(format!("Couldn't join the group: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn invite_link(&mut self, chat: String, reset: bool) {
        let (Some(client), Ok(group)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client.groups().get_invite_link(&group, reset).await {
                Ok(code) => {
                    // The server gives the code, or the whole link.
                    let link = if code.starts_with("https://") {
                        code
                    } else {
                        format!("https://chat.whatsapp.com/{code}")
                    };
                    Input::InviteLink { chat, link, reset }
                }
                Err(error) => Input::Error(format!("Couldn't get the invite link: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// One of a group's settings: `announce` (only admins send messages),
    /// `locked` (only admins edit the group's info), `admin_add` (only admins
    /// add members) or `approval` (admins approve new members).
    pub(super) fn group_setting(&mut self, chat: String, setting: String, on: bool) {
        let (Some(client), Ok(group)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let groups = client.groups();
            let result = match setting.as_str() {
                "announce" => groups.set_announce(&group, on).await,
                "locked" => groups.set_locked(&group, on).await,
                "admin_add" => {
                    let mode = if on {
                        MemberAddMode::AdminAdd
                    } else {
                        MemberAddMode::AllMemberAdd
                    };
                    groups.set_member_add_mode(&group, mode).await
                }
                "approval" => {
                    let mode = if on {
                        MembershipApprovalMode::On
                    } else {
                        MembershipApprovalMode::Off
                    };
                    groups.set_membership_approval(&group, mode).await
                }
                "allow_admin_reports" => groups.set_allow_admin_reports(&group, on).await,
                _ => return,
            };
            let input = match result {
                Ok(()) => Input::DetailsRefresh(chat),
                Err(error) => Input::Error(format!("Couldn't change the group setting: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// Pending requests to join a group (for admins): answered with a
    /// `join_requests` event.
    pub(super) fn get_join_requests(&mut self, chat: String) {
        let (Some(client), Ok(group)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            match client.groups().get_membership_requests(&group).await {
                Ok(requests) => {
                    let list = requests
                        .into_iter()
                        .map(|req| (req.jid, req.request_time.unwrap_or(0) as i64))
                        .collect();
                    let _ = inputs.send(Input::JoinRequests {
                        chat,
                        requests: list,
                    });
                }
                Err(error) => {
                    log::debug!("join requests not fetched: {error}");
                    let _ = inputs.send(Input::JoinRequests {
                        chat,
                        requests: Vec::new(),
                    });
                }
            }
        });
    }

    pub(super) fn join_requests_fetched(&self, chat: &str, requests: Vec<(Jid, i64)>) {
        let entries: Vec<JoinRequestEntry> = requests
            .into_iter()
            .map(|(jid, ts)| {
                let id = self.chat_id(&jid);
                JoinRequestEntry {
                    name: self.name_of(&id),
                    jid: jid.to_string(),
                    id,
                    ts,
                }
            })
            .collect();
        self.emit.emit(&Event::JoinRequests {
            chat,
            requests: entries,
        });
    }

    /// Approves or rejects pending requests to join a group.
    pub(super) fn resolve_join_requests(
        &mut self,
        chat: String,
        members: Vec<String>,
        approve: bool,
    ) {
        let (Some(client), Ok(group)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let people: Vec<Jid> = members
            .iter()
            .filter_map(|member| member.parse::<Jid>().ok())
            .collect();
        if people.is_empty() {
            return;
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let groups = client.groups();
            let result = if approve {
                groups.approve_membership_requests(&group, &people).await
            } else {
                groups.reject_membership_requests(&group, &people).await
            };
            match result {
                Ok(_) => {
                    let _ = inputs.send(Input::Notice(if approve {
                        "Request approved".to_owned()
                    } else {
                        "Request declined".to_owned()
                    }));
                    let _ = inputs.send(Input::DetailsRefresh(chat));
                }
                Err(error) => {
                    let _ = inputs.send(Input::Error(format!(
                        "Couldn't answer the join request: {error}"
                    )));
                }
            }
        });
    }

    /// Changes or removes a group's icon (JPEG file, or none to remove).
    pub(super) fn set_group_picture(&mut self, chat: String, path: Option<String>) {
        let (Some(client), Ok(group)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let _ = self.store.forget_avatar(&chat);
        self.forget_full_picture(&chat);
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let result = match path {
                Some(path) => match tokio::task::spawn_blocking(move || std::fs::read(path))
                    .await
                    .unwrap_or_else(|error| Err(std::io::Error::other(error)))
                {
                    Ok(bytes) => client
                        .groups()
                        .set_profile_picture(&group, bytes)
                        .await
                        .map(|_| true),
                    Err(error) => {
                        let _ = inputs
                            .send(Input::Error(format!("Couldn't read the picture: {error}")));
                        return;
                    }
                },
                None => client
                    .groups()
                    .remove_profile_picture(&group)
                    .await
                    .map(|_| false),
            };
            match result {
                Ok(changed) => {
                    let _ = inputs.send(Input::GroupPictureSaved { chat, changed });
                }
                Err(error) => {
                    let _ = inputs.send(Input::Error(format!(
                        "Couldn't change the group picture: {error}"
                    )));
                }
            }
        });
    }

    pub(super) fn group_picture_saved(&mut self, chat: String, changed: bool) {
        let _ = self.store.forget_avatar(&chat);
        self.forget_full_picture(&chat);
        self.emit.emit(&Event::Avatar {
            id: &chat,
            path: "",
        });
        if changed {
            self.get_avatar(chat);
            self.emit.emit(&Event::Notice {
                text: "Group icon updated",
            });
        } else {
            self.emit.emit(&Event::Notice {
                text: "Group icon removed",
            });
        }
    }

    /// Reports a message in a group to the group's admins.
    pub(super) fn report_to_admins(&mut self, chat: String, id: String) {
        let (Some(client), Ok(group)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        if id.trim().is_empty() {
            return;
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let ids = [id];
            let input = match client
                .groups()
                .report_messages_to_admins(&group, &ids)
                .await
            {
                Ok(()) => Input::Notice("Reported to group admins".to_owned()),
                Err(error) => Input::Error(format!("Couldn't send the report: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// A group's name (`what` "name") or description ("description"; empty
    /// removes it).
    pub(super) fn set_group_text(&mut self, chat: String, what: String, text: String) {
        let (Some(client), Ok(group)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let text = text.trim().to_owned();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let groups = client.groups();
            let result = if what == "name" {
                match GroupSubject::new(text.clone()) {
                    Ok(subject) => groups
                        .set_subject(&group, subject)
                        .await
                        .map_err(|error| error.to_string()),
                    Err(error) => Err(error.to_string()),
                }
            } else {
                let description = if text.is_empty() {
                    Ok(None)
                } else {
                    GroupDescription::new(text.clone()).map(Some)
                };
                match description {
                    Ok(description) => groups
                        .set_description(&group, description, PreviousDescription::Resolve)
                        .await
                        .map_err(|error| error.to_string()),
                    Err(error) => Err(error.to_string()),
                }
            };
            let input = match result {
                Ok(()) => {
                    if what == "name" && !text.is_empty() {
                        let _ = inputs.send(Input::GroupRenamed {
                            chat: chat.clone(),
                            name: text,
                        });
                    }
                    Input::DetailsRefresh(chat)
                }
                Err(error) => Input::Error(if what == "name" {
                    format!("Couldn't change the group name: {error}")
                } else {
                    format!("Couldn't change the group description: {error}")
                }),
            };
            let _ = inputs.send(input);
        });
    }

    /// The group renamed here: its name in the list follows at once.
    pub(super) fn group_renamed(&mut self, chat: &str, name: &str) {
        let _ = self.store.set_name(chat, name);
        self.emit_chats();
    }

    /// Our own tag in a group (empty removes it), sent to the group as
    /// WhatsApp sends it, and kept here for our info and the member list.
    pub(super) fn set_own_label(&mut self, chat: String, label: String) {
        let (Some(client), Ok(group)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let label: String = label.trim().chars().take(MEMBER_LABEL_MAX).collect();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client
                .groups()
                .update_member_label(&group, label.clone())
                .await
            {
                Ok(()) => Input::OwnLabel { chat, label },
                Err(error) => Input::Error(format!("Couldn't save the member tag: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// Our tag went through: kept, shown, and the info built again.
    pub(super) fn own_label_set(&mut self, chat: String, label: String) {
        self.own_label_at.insert(chat.clone(), now());
        if let Some(me) = self.me.clone().and_then(|me| me.parse::<Jid>().ok()) {
            self.label_changed(&chat, &me, &label);
        }
        self.emit.emit(&Event::Notice {
            text: if label.is_empty() {
                "Member tag removed"
            } else {
                "Member tag saved"
            },
        });
        self.chat_details(chat);
    }
}

/// How long a member tag can be, as WhatsApp allows.
pub(super) const MEMBER_LABEL_MAX: usize = 30;
