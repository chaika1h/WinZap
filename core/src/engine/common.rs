//! Contact info's extras: the groups we share with someone, and usernames.

use std::collections::HashMap;

use whatsapp_rust::usync::{
    UsyncContext, UsyncMode, UsyncOutcome, UsyncProtocol, UsyncProtocolResult, UsyncQuery,
    UsyncUser,
};

use super::*;

/// Where the rosters are kept between sessions (in the archive's meta).
const KEPT_ROSTERS: &str = "rosters";

/// A group we share with someone, as contact info lists it.
#[derive(Debug, Clone, Serialize)]
pub(super) struct CommonGroup {
    pub id: String,
    pub name: String,
    /// "Ada", "Ali", "~Veli Deniz", "+905551234567", "You": us last.
    pub members: Vec<String>,
}

/// Someone's username (without the "@"), when they have one; `Ok(None)` when
/// the server answered with no username, `Err(())` on query failure.
pub(super) async fn fetch_username(client: &Client, jid: &Jid) -> Result<Option<String>, ()> {
    let query = UsyncQuery::new(
        UsyncMode::Query,
        UsyncContext::Interactive,
        vec![UsyncProtocol::Username],
        vec![UsyncUser::from_jid(jid.to_user_jid())],
    )
    .map_err(|_| ())?;
    let response = client.query_usync(query).await.map_err(|_| ())?;
    Ok(response.users.into_iter().find_map(|user| {
        user.protocols
            .into_iter()
            .find_map(|protocol| match protocol {
                UsyncProtocolResult::Username(UsyncOutcome::Value(Some(name)))
                    if !name.is_empty() =>
                {
                    Some(name.to_string())
                }
                _ => None,
            })
    }))
}

/// Every group we are in, with its members: one list, then one batch.
async fn fetch_rosters(client: &Client) -> Result<Vec<(Jid, String, Vec<Jid>)>, String> {
    let groups = client
        .groups()
        .list_participating()
        .await
        .map_err(|error| error.to_string())?;
    let ids: Vec<Jid> = groups.into_iter().map(|group| group.id).collect();
    let mut rosters = Vec::new();
    for chunk in ids.chunks(200) {
        let found = client
            .groups()
            .fetch_metadata_batch(chunk)
            .await
            .map_err(|error| error.to_string())?;
        for result in found {
            if let whatsapp_rust::GroupLookupResult::Found(mut metadata) = result {
                client
                    .groups()
                    .resolve_participant_addresses(&mut metadata)
                    .await;
                let members = metadata
                    .participants
                    .iter()
                    .map(|member| member.phone_number.clone().unwrap_or(member.jid.clone()))
                    .collect();
                rosters.push((
                    metadata.id.clone(),
                    metadata.subject.clone().unwrap_or_default(),
                    members,
                ));
            }
        }
    }
    Ok(rosters)
}

impl Engine {
    /// The groups we share with a person, as a `common_groups` event: at
    /// once when the groups' members are known, else once they are.
    pub(super) fn common_groups(&mut self, chat: &str) {
        if !chat.ends_with("@s.whatsapp.net") && !chat.ends_with("@lid") || self.is_me(chat) {
            return;
        }
        if self.rosters.is_some() {
            self.emit_common_groups(chat);
        }
        // Kept from the last session (or none yet): fetched once, and sent
        // again when they come.
        if !self.rosters_fresh {
            self.common_waiting.insert(chat.to_owned());
            self.load_rosters();
        }
    }

    /// The rosters kept from the last fetch.
    pub(super) fn kept_rosters(&self) -> Option<HashMap<String, (String, Vec<String>)>> {
        self.store
            .meta(KEPT_ROSTERS)
            .and_then(|json| serde_json::from_str(&json).ok())
    }

    /// Every group's members, fetched once (the answer comes as
    /// `Input::Rosters`).
    pub(super) fn load_rosters(&mut self) {
        if self.rosters_fresh || self.rosters_loading || !self.connected {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        self.rosters_loading = true;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let result = fetch_rosters(&client).await;
            let _ = inputs.send(Input::Rosters(result));
        });
    }

    pub(super) fn rosters_arrived(&mut self, result: Result<Vec<(Jid, String, Vec<Jid>)>, String>) {
        self.rosters_loading = false;
        let rosters = match result {
            Ok(rosters) => rosters,
            Err(error) => {
                log::info!("groups in common not fetched: {error}");
                self.common_waiting.clear();
                return;
            }
        };
        let mut known = HashMap::new();
        for (group, name, members) in rosters {
            let group = self.chat_id(&group);
            let members = members.iter().map(|member| self.chat_id(member)).collect();
            known.insert(group, (name, members));
        }
        if let Ok(json) = serde_json::to_string(&known) {
            let _ = self.store.set_meta(KEPT_ROSTERS, &json);
        }
        self.rosters = Some(known);
        self.rosters_fresh = true;
        for chat in std::mem::take(&mut self.common_waiting) {
            self.emit_common_groups(&chat);
        }
        // A search that asked before they were known: again, with them.
        if let Some(waiting) = self.search_waiting.take() {
            self.search(
                &waiting.query,
                None,
                waiting.limit,
                &waiting.people,
                &waiting.spoken,
                waiting.filter.as_borrowed(),
            );
        }
    }

    fn emit_common_groups(&self, chat: &str) {
        let Some(rosters) = &self.rosters else {
            return;
        };
        let mut groups: Vec<(i64, CommonGroup)> = rosters
            .iter()
            .filter(|(_, (_, members))| members.iter().any(|member| member == chat))
            .map(|(group, (subject, members))| {
                // As WhatsApp lists them: our contacts by first name, then
                // others by the name they chose ("~name"), then numbers; us last.
                let mut saved = Vec::new();
                let mut named = Vec::new();
                let mut numbers = Vec::new();
                for member in members.iter().filter(|member| !self.is_me(member)) {
                    if let Some(contact) = self.store.contact(member) {
                        saved.push(first_name(&contact));
                    } else if let Some(own) =
                        self.store.name(member).filter(|name| !name.is_empty())
                    {
                        named.push(format!("~{own}"));
                    } else if let Some(user) = member.strip_suffix("@s.whatsapp.net") {
                        numbers.push(format!("+{user}"));
                    }
                }
                for list in [&mut saved, &mut named, &mut numbers] {
                    list.sort_by_key(|name| name.to_lowercase());
                }
                let mut names: Vec<String> = saved
                    .into_iter()
                    .chain(named)
                    .chain(numbers)
                    .take(40)
                    .collect();
                names.push("You".to_owned());
                let active = self
                    .store
                    .newest_message(group)
                    .ok()
                    .flatten()
                    .map(|newest| newest.3)
                    .unwrap_or(0);
                (
                    active,
                    CommonGroup {
                        id: group.clone(),
                        // Our own name for it, else its subject from the server.
                        name: Some(self.store.chat_name(group))
                            .filter(|name| {
                                name != group && !name.starts_with('+') && !name.is_empty()
                            })
                            .unwrap_or_else(|| subject.clone()),
                        members: names,
                    },
                )
            })
            .collect();
        // The most recently active first, as WhatsApp orders them.
        groups.sort_by(|a, b| {
            b.0.cmp(&a.0)
                .then(a.1.name.to_lowercase().cmp(&b.1.name.to_lowercase()))
        });
        let groups: Vec<CommonGroup> = groups.into_iter().map(|(_, group)| group).collect();
        self.emit.emit(&Event::CommonGroups {
            chat,
            groups: &groups,
        });
    }

    /// Groups shared with any of `people` (a search's contacts), each with
    /// the first of them in it; the most recently active first. None while
    /// the groups' members aren't known yet.
    pub(super) fn groups_with(&self, people: &[String]) -> Option<Vec<SharedGroup>> {
        let rosters = self.rosters.as_ref()?;
        let mut found: Vec<(i64, SharedGroup)> = rosters
            .iter()
            .filter_map(|(group, (subject, members))| {
                let person = people.iter().find(|person| members.contains(person))?;
                let active = self
                    .store
                    .newest_message(group)
                    .ok()
                    .flatten()
                    .map(|newest| newest.3)
                    .unwrap_or(0);
                let name = Some(self.store.chat_name(group))
                    .filter(|name| name != group && !name.starts_with('+') && !name.is_empty())
                    .unwrap_or_else(|| subject.clone());
                Some((
                    active,
                    SharedGroup {
                        group: group.clone(),
                        name,
                        person: person.clone(),
                        ts: active,
                    },
                ))
            })
            .collect();
        found.sort_by_key(|a| std::cmp::Reverse(a.0));
        Some(found.into_iter().map(|(_, group)| group).take(30).collect())
    }
}

/// A group a search lists for a contact found by name ("Groups in common").
#[derive(Debug, Serialize)]
pub(super) struct SharedGroup {
    pub group: String,
    pub name: String,
    /// The contact found who is in it.
    pub person: String,
    /// Its newest message's time; 0 for none.
    pub ts: i64,
}
