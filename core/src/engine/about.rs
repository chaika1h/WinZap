//! What people say about themselves, and the tags group members give
//! themselves.
//!
//! WhatsApp has two abouts: the old one, and the newer "text status" (an
//! emoji, a short text and how long it lasts) that phones now set. Both are
//! asked for; the newer wins while it lasts.

use std::collections::HashMap;
use std::time::Duration;

use super::*;

/// Someone's about as shown: the newer text status when there is one.
#[derive(Debug, Clone, Default, Serialize)]
pub(super) struct About {
    pub text: String,
    pub emoji: String,
    /// When it ends, in seconds since 1970; 0 when it stays.
    pub until: i64,
}

impl About {
    pub fn shown(&self) -> String {
        match (self.emoji.is_empty(), self.text.is_empty()) {
            (false, false) => format!("{} {}", self.emoji, self.text),
            (false, true) => self.emoji.clone(),
            _ => self.text.clone(),
        }
    }
}

/// How long an about query may take before it is given up on.
const ABOUT_TIMEOUT: Duration = Duration::from_secs(15);
/// The old about's query is given less: the server can leave it unanswered
/// for good, and the two queries' answers wait for each other.
const OLD_ABOUT_TIMEOUT: Duration = Duration::from_secs(5);
/// Timed out this many times in a row, the old about isn't asked for again
/// this session: then it never answers, and each info page's about waited
/// the whole timeout for nothing.
const OLD_ABOUT_GIVE_UP: u32 = 2;
static OLD_ABOUT_TIMEOUTS: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(0);

/// Resets the consecutive legacy-About timeout counter on reconnect or logout.
pub(super) fn reset_old_about_timeouts() {
    OLD_ABOUT_TIMEOUTS.store(0, std::sync::atomic::Ordering::Relaxed);
}

/// The abouts of these people, by the number (or LID) part of their id.
///
/// Two queries, side by side, so one failing leaves the other, both sent
/// exactly as the library sends them but read here, one person at a time:
/// - the old about, with the privacy token of each person we hold one for
///   (people who share it only with their contacts need it); the library
///   drops the whole answer when anyone in it is refused;
/// - the newer text status; the library drops the whole answer when one
///   lasts "until changed" (`ephemeral_duration_sec="-1"`).
///
/// The newer one wins while it lasts.
pub(super) async fn fetch_abouts(client: &Client, jids: &[Jid]) -> HashMap<String, About> {
    let mut found: HashMap<String, About> = HashMap::new();
    for chunk in jids.chunks(200) {
        let chunk: Vec<Jid> = chunk.iter().map(Jid::to_user_jid).collect();
        use std::sync::atomic::Ordering;
        let ask_old = OLD_ABOUT_TIMEOUTS.load(Ordering::Relaxed) < OLD_ABOUT_GIVE_UP;
        let (old, newer) = tokio::join!(
            async {
                if ask_old {
                    query_old(client, &chunk).await
                } else {
                    Ok(HashMap::new())
                }
            },
            query_text_statuses(client, &chunk)
        );
        if ask_old && old.is_ok() {
            OLD_ABOUT_TIMEOUTS.store(0, Ordering::Relaxed);
        }
        let timed_out = matches!(&old, Err(error) if error.contains("timed out"));
        if timed_out && OLD_ABOUT_TIMEOUTS.fetch_add(1, Ordering::Relaxed) + 1 == OLD_ABOUT_GIVE_UP
        {
            log::info!("old abouts not answered; not asked for again this session");
        }
        let old_found = match old {
            Ok(old) => {
                let count = old.len();
                found.extend(old);
                count
            }
            Err(error) => {
                log::info!("old abouts not fetched: {error}");
                0
            }
        };
        let newer_found = match newer {
            Ok(newer) => {
                let count = newer.len();
                for (keys, about) in newer {
                    for key in keys {
                        found.insert(key, about.clone());
                    }
                }
                count
            }
            Err(error) => {
                log::info!("text statuses not fetched: {error}");
                0
            }
        };
        log::info!(
            "abouts for {} people: {old_found} old, {newer_found} text statuses",
            chunk.len()
        );
    }
    found
}

/// A query's own id, shaped as the library's ("<number>.<number>-<count>").
fn query_id() -> String {
    use std::sync::atomic::{AtomicU32, Ordering};
    static NEXT: AtomicU32 = AtomicU32::new(1);
    let millis = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|time| time.as_millis())
        .unwrap_or(0);
    format!(
        "{}.{}-{}",
        millis / 1000,
        millis % 100_000,
        NEXT.fetch_add(1, Ordering::Relaxed)
    )
}

/// The old about, asked for as the library asks (with a person's privacy
/// token, `<status><tctoken/></status>`, where we hold one) but read here:
/// the library throws the whole answer away when one person in it is
/// refused, which in a group of any size is nearly always.
async fn query_old(client: &Client, jids: &[Jid]) -> Result<HashMap<String, About>, String> {
    use whatsapp_rust::NodeBuilder;
    use whatsapp_rust::request::InfoQuery;
    use whatsapp_rust::wacore_binary::NodeContent;

    let mut users = Vec::new();
    // The LID's number part to the phone's, to file answers under both.
    let mut phones: HashMap<String, String> = HashMap::new();
    for jid in jids {
        let lid = match client.get_lid_pn_entry(jid).await {
            Ok(Some(entry)) => Some(entry.lid.to_string()),
            _ => None,
        };
        let key = lid.clone().unwrap_or_else(|| jid.user.to_string());
        if let Some(lid) = lid {
            phones.insert(lid, jid.user.to_string());
        }
        let token = match client.tc_token().get(&key).await {
            Ok(Some(entry)) if !entry.token.is_empty() => Some(entry.token),
            _ => None,
        };
        let mut user = NodeBuilder::new("user").attr("jid", jid.clone());
        if let Some(token) = token {
            user = user.children([NodeBuilder::new("status")
                .children([NodeBuilder::new("tctoken").bytes(token).build()])
                .build()]);
        }
        users.push(user.build());
    }
    if users.is_empty() {
        return Ok(HashMap::new());
    }
    let usync = NodeBuilder::new("usync")
        .attr("sid", query_id())
        .attr("mode", "query")
        .attr("context", "interactive")
        .attr("index", "0")
        .attr("last", "true")
        .children([
            NodeBuilder::new("query")
                .children([NodeBuilder::new("status").build()])
                .build(),
            NodeBuilder::new("list").children(users).build(),
        ])
        .build();
    let mut query = InfoQuery::get(
        "usync",
        Jid::new("", whatsapp_rust::Server::Pn),
        Some(NodeContent::Nodes(vec![usync])),
    );
    query.timeout = Some(OLD_ABOUT_TIMEOUT);
    let response = client
        .send_iq(query)
        .await
        .map_err(|error| error.to_string())?;
    let mut found = HashMap::new();
    let root = response.get();
    let Some(list) = root
        .get_optional_child("usync")
        .and_then(|usync| usync.get_optional_child("list"))
    else {
        return Ok(found);
    };
    for user in list.get_children_by_tag("user") {
        let Some(status) = user.get_optional_child("status") else {
            continue;
        };
        if status.get_optional_child("error").is_some() {
            continue;
        }
        let Some(text) = status
            .content_as_string()
            .filter(|text| !text.trim().is_empty())
        else {
            continue;
        };
        let Some(id) = user
            .get_attr("jid")
            .map(|value| value.as_str().into_owned())
        else {
            continue;
        };
        let number = id.split(['@', ':']).next().unwrap_or_default().to_owned();
        let about = About {
            text: text.to_string(),
            ..About::default()
        };
        if let Some(phone) = phones.get(&number) {
            found.insert(phone.clone(), about.clone());
        }
        found.insert(number, about);
    }
    Ok(found)
}

/// The current text statuses: (the ids' number parts, the about).
async fn query_text_statuses(
    client: &Client,
    jids: &[Jid],
) -> Result<Vec<(Vec<String>, About)>, String> {
    use whatsapp_rust::NodeBuilder;
    use whatsapp_rust::request::InfoQuery;
    use whatsapp_rust::wacore_binary::NodeContent;

    let users = jids
        .iter()
        .map(|jid| NodeBuilder::new("user").attr("jid", jid.clone()).build());
    let usync = NodeBuilder::new("usync")
        .attr("sid", query_id())
        .attr("mode", "query")
        .attr("context", "interactive")
        .attr("index", "0")
        .attr("last", "true")
        .children([
            NodeBuilder::new("query")
                .children([NodeBuilder::new("text_status").build()])
                .build(),
            NodeBuilder::new("list").children(users).build(),
        ])
        .build();
    let mut query = InfoQuery::get(
        "usync",
        Jid::new("", whatsapp_rust::Server::Pn),
        Some(NodeContent::Nodes(vec![usync])),
    );
    query.timeout = Some(ABOUT_TIMEOUT);
    let response = client
        .send_iq(query)
        .await
        .map_err(|error| error.to_string())?;

    let root = response.get();
    let Some(list) = root
        .get_optional_child("usync")
        .and_then(|usync| usync.get_optional_child("list"))
    else {
        return Err(format!(
            "an answer without a list (<{}> with {} children)",
            root.tag,
            root.children().map(<[_]>::len).unwrap_or(0)
        ));
    };
    let attr = |node: &whatsapp_rust::wacore_binary::NodeRef<'_>, key: &str| {
        node.get_attr(key).map(|value| value.as_str().into_owned())
    };
    let mut found = Vec::new();
    let mut refused = Vec::new();
    for user in list.get_children_by_tag("user") {
        let Some(status) = user.get_optional_child("text_status") else {
            continue;
        };
        if let Some(error) = status.get_optional_child("error") {
            refused.push(attr(error, "code").unwrap_or_default());
            continue;
        }
        let text = attr(status, "text").unwrap_or_default();
        let emoji = status
            .get_optional_child("emoji")
            .and_then(|emoji| attr(emoji, "content"))
            .unwrap_or_default();
        if text.trim().is_empty() && emoji.is_empty() {
            continue;
        }
        let updated = attr(status, "last_update_time")
            .and_then(|time| time.parse::<i64>().ok())
            .map(|time| {
                if time > 100_000_000_000 {
                    time / 1000
                } else {
                    time
                }
            })
            .unwrap_or(0);
        let lasts = attr(status, "ephemeral_duration_sec")
            .and_then(|seconds| seconds.parse::<i64>().ok())
            .unwrap_or(-1);
        let until = if lasts > 0 && updated > 0 {
            updated + lasts
        } else {
            0
        };
        if until != 0 && until <= now() {
            continue;
        }
        let keys = ["jid", "pn_jid"]
            .into_iter()
            .filter_map(|key| attr(user, key))
            .map(|jid| jid.split(['@', ':']).next().unwrap_or_default().to_owned())
            .collect();
        found.push((keys, About { text, emoji, until }));
    }
    if !refused.is_empty() {
        log::info!("text statuses refused: codes {refused:?}");
    }
    Ok(found)
}

impl Engine {
    /// Our own about: emoji, text and how long it lasts (seconds; none for
    /// ever). Both empty clears it.
    pub(super) fn set_about(&mut self, text: String, emoji: String, seconds: Option<u64>) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let profile = client.profile();
            let result = if text.trim().is_empty() && emoji.trim().is_empty() {
                profile.clear_text_status().await
            } else {
                let expiry = match seconds {
                    Some(seconds) if seconds > 0 => {
                        whatsapp_rust::TextStatusExpiry::After(Duration::from_secs(seconds))
                    }
                    _ => whatsapp_rust::TextStatusExpiry::Never,
                };
                profile
                    .set_text_status(
                        text.trim(),
                        Some(emoji.trim()).filter(|e| !e.is_empty()),
                        expiry,
                    )
                    .await
            };
            let input = match result {
                Ok(()) => Input::ProfileSaved("about"),
                Err(error) => Input::Error(format!("Couldn't change your About: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// A group's members' tags, from its info, once a session: the tags
    /// shown by their names on their messages.
    pub(super) fn refresh_labels(&mut self, chat: &str) {
        if !chat.ends_with("@g.us")
            || !self.connected
            || !self.labels_fetched.insert(chat.to_owned())
        {
            return;
        }
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return;
        };
        let chat = chat.to_owned();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            match client.groups().fetch_metadata(&jid).await {
                Ok(metadata) => {
                    let labels = metadata
                        .participants
                        .into_iter()
                        .map(|member| {
                            let label = member
                                .details
                                .as_ref()
                                .and_then(|details| details.participant_label.clone())
                                .map(|label| label.to_string())
                                .unwrap_or_default();
                            (member.phone_number.unwrap_or(member.jid), label)
                        })
                        .collect();
                    let _ = inputs.send(Input::MemberLabels { chat, labels });
                }
                Err(error) => log::debug!("member tags not fetched: {error}"),
            }
        });
    }

    /// Tags learned for a group's members (empty: none). Kept, and sent to
    /// the interface when any changed.
    pub(super) fn labels_learned(&mut self, chat: &str, labels: Vec<(Jid, String)>) {
        let known = self.store.member_labels(chat);
        let mut changed = false;
        for (jid, label) in labels {
            let member = self.chat_id(&jid);
            if self.is_me(&member) && self.own_label_fresh(chat) {
                continue;
            }
            let label = label.trim().to_owned();
            // The group's info leaves tags out more often than not: an
            // empty one there removes nothing.
            if label.is_empty() {
                continue;
            }
            if known.get(&member).map(String::as_str).unwrap_or("") != label {
                let _ = self.store.set_member_label(chat, &member, &label);
                changed = true;
            }
        }
        if changed {
            let labels = self.store.member_labels(chat);
            self.emit.emit(&Event::MemberLabels {
                chat,
                labels: &labels,
            });
        }
    }

    /// A member changed their tag in a group (a protocol message).
    pub(super) fn label_changed(&mut self, chat: &str, sender: &Jid, label: &str) {
        let known = self.store.member_labels(chat);
        let member = self.chat_id(sender);
        if known.get(&member).map(String::as_str).unwrap_or("") == label.trim() {
            return;
        }
        let _ = self.store.set_member_label(chat, &member, label.trim());
        let labels = self.store.member_labels(chat);
        self.emit.emit(&Event::MemberLabels {
            chat,
            labels: &labels,
        });
    }

    /// We set our tag in this group a moment ago: ours is the newest.
    pub(super) fn own_label_fresh(&self, chat: &str) -> bool {
        self.own_label_at
            .get(chat)
            .is_some_and(|&at| now() - at < OWN_LABEL_GRACE)
    }
}

/// How long our own tag, just set, wins over the group's info.
const OWN_LABEL_GRACE: i64 = 10 * 60;
