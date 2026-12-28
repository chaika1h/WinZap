//! The Privacy page's settings beyond the plain ones: the people left out
//! of "My contacts except…", the default disappearing messages timer, link
//! previews, and who our statuses go to.

use super::people::ContactEntry;
use super::*;
use whatsapp_rust::wacore::iq::privacy::{
    DisallowedListAction, DisallowedListUpdate, DisallowedListUserEntry, PrivacyCategory,
};
use whatsapp_rust::wacore::request::InfoQuery;
use whatsapp_rust::wacore_binary::NodeContent;
use whatsapp_rust::{NodeBuilder, Server};

/// Our own default disappearing messages timer, in seconds.
pub(super) const DEFAULT_TIMER: &str = "default_timer";
/// "1" when link previews are off for the account.
pub(super) const LINK_PREVIEWS_OFF: &str = "link_previews_off";
/// "1" when WhatsApp's "Silence unknown callers" privacy setting is enabled.
pub(super) const SILENCE_UNKNOWN_CALLERS: &str = "silence_unknown_callers";

/// How long what was changed here stands, whatever is told meanwhile: an
/// answer on its way as it was changed, or given before all of WhatsApp's
/// servers know, still says what it was.
const SETTLES: Duration = Duration::from_secs(5);

/// The settings changed here a moment ago: category to its new value.
#[derive(Default)]
pub(super) struct PrivacyAsked(HashMap<String, (String, Instant)>);

impl PrivacyAsked {
    pub(super) fn ask(&mut self, category: &str, value: &str, at: Instant) {
        self.0.insert(category.to_owned(), (value.to_owned(), at));
    }

    /// WhatsApp wouldn't have it (unless another was asked for since): what
    /// it says holds again.
    pub(super) fn refused(&mut self, category: &str, value: &str) {
        if self
            .0
            .get(category)
            .is_some_and(|(asked, _)| asked == value)
        {
            self.0.remove(category);
        }
    }

    /// What a setting was changed to, while that stands.
    fn standing(&self, category: &str, at: Instant) -> Option<&str> {
        self.0
            .get(category)
            .filter(|(_, asked)| at.duration_since(*asked) < SETTLES)
            .map(|(value, _)| value.as_str())
    }

    /// What WhatsApp told, with what was changed since in its place. Returns
    /// whether it told otherwise: it is to be asked again, later.
    pub(super) fn settle(&mut self, told: &mut [(String, String)], at: Instant) -> bool {
        self.0
            .retain(|_, (_, asked)| at.duration_since(*asked) < SETTLES);
        let mut otherwise = false;
        for (category, value) in told {
            if let Some(asked) = self.standing(category, at)
                && asked != value.as_str()
            {
                asked.clone_into(value);
                otherwise = true;
            }
        }
        otherwise
    }
}

impl Engine {
    /// What WhatsApp holds, told: shown, but for what was just changed here.
    pub(super) fn privacy_told(&mut self, mut settings: Vec<(String, String)>) {
        if self.privacy_asked.settle(&mut settings, Instant::now())
            && let Some(client) = self.client.clone()
        {
            let inputs = self.inputs.clone();
            tokio::spawn(async move {
                tokio::time::sleep(SETTLES).await;
                refetch_privacy(&client, &inputs).await;
            });
        }
        if let Some((_, value)) = settings.iter().find(|(cat, _)| cat == "calladd") {
            let silence = if matches!(value.as_str(), "known" | "contacts") {
                "1"
            } else {
                "0"
            };
            let _ = self.store.set_meta(SILENCE_UNKNOWN_CALLERS, silence);
        }
        self.emit_privacy(settings);
    }

    /// The privacy settings, with the ones kept elsewhere added as if
    /// they were categories: `default_timer`, `linkpreviews`, `statusaudience`.
    pub(super) fn emit_privacy(&self, mut settings: Vec<(String, String)>) {
        settings.push((
            "default_timer".to_owned(),
            self.privacy_asked
                .standing(DEFAULT_TIMER, Instant::now())
                .map(str::to_owned)
                .or_else(|| self.store.meta(DEFAULT_TIMER))
                .unwrap_or_else(|| "0".to_owned()),
        ));
        settings.push((
            "linkpreviews".to_owned(),
            if self.store.meta(LINK_PREVIEWS_OFF).as_deref() == Some("1") {
                "off"
            } else {
                "on"
            }
            .to_owned(),
        ));
        if let Some(client) = &self.client
            && let Some(audience) = client.status().audience()
        {
            use whatsapp_rust::protobuf::EnumValue;
            use whatsapp_rust::waproto::whatsapp::sync_action_value::status_privacy_action::StatusDistributionMode as Mode;
            let mode = match audience.mode {
                Some(EnumValue::Known(Mode::DENY_LIST)) => "except",
                Some(EnumValue::Known(Mode::ALLOW_LIST)) => "only",
                _ => "contacts",
            };
            settings.push(("statusaudience".to_owned(), mode.to_owned()));
            settings.push((
                "statusaudience_count".to_owned(),
                audience.user_jid.len().to_string(),
            ));
        }
        self.emit.emit(&Event::Privacy { settings });
    }

    /// Who is left out of a "My contacts except…" setting, and the list's
    /// hash a change needs: answered with a `privacy_list` event.
    pub(super) fn get_privacy_list(&self, category: String) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let list = NodeBuilder::new("list")
                .attr("name", category.clone())
                .attr("value", "contact_blacklist")
                .build();
            let query = InfoQuery::get(
                "privacy",
                Jid::new("", Server::Pn),
                Some(NodeContent::Nodes(vec![
                    NodeBuilder::new("privacy").children([list]).build(),
                ])),
            );
            match client.send_iq(query).await {
                Ok(response) => {
                    let (dhash, people) = parse_list(&response.to_owned_node());
                    let _ = inputs.send(Input::PrivacyList {
                        category,
                        dhash,
                        people: Some(people),
                    });
                }
                Err(error) => {
                    log::info!("privacy list not read: {error}");
                    let _ = inputs.send(Input::PrivacyList {
                        category,
                        dhash: String::new(),
                        people: None,
                    });
                }
            }
        });
    }

    pub(super) fn privacy_list_arrived(
        &self,
        category: &str,
        dhash: &str,
        people: Option<Vec<String>>,
    ) {
        let read = people.is_some();
        let mut entries: Vec<ContactEntry> = people
            .unwrap_or_default()
            .iter()
            .map(|jid| {
                let id = jid
                    .parse::<Jid>()
                    .map(|jid| self.chat_id(&jid))
                    .unwrap_or_else(|_| jid.clone());
                ContactEntry {
                    name: self.name_of(&id),
                    id,
                }
            })
            .collect();
        entries.sort_by_key(|person| person.name.to_lowercase());
        self.emit.emit(&Event::PrivacyList {
            category,
            dhash,
            people: entries,
            read,
        });
    }

    /// "My contacts except…" with these people added to and removed from
    /// those left out.
    pub(super) fn set_privacy_except(
        &mut self,
        category: String,
        dhash: String,
        add: Vec<String>,
        remove: Vec<String>,
    ) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let entry = |id: &String, action| {
            let jid = id.parse::<Jid>().ok()?;
            Some(DisallowedListUserEntry {
                action,
                pn_jid: jid.is_pn().then(|| jid.clone()),
                jid,
            })
        };
        let users: Vec<DisallowedListUserEntry> = add
            .iter()
            .filter_map(|id| entry(id, DisallowedListAction::Add))
            .chain(
                remove
                    .iter()
                    .filter_map(|id| entry(id, DisallowedListAction::Remove)),
            )
            .collect();
        self.privacy_asked
            .ask(&category, "contact_blacklist", Instant::now());
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let update = DisallowedListUpdate { dhash, users };
            let which = PrivacyCategory::from(category.as_str());
            if let Err(error) = client.set_privacy_disallowed_list(which, update).await {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't change the privacy setting: {error}"
                )));
                let _ = inputs.send(Input::PrivacyRefused {
                    category,
                    value: "contact_blacklist".to_owned(),
                });
            }
            refetch_privacy(&client, &inputs).await;
        });
    }

    pub(super) fn set_default_timer(&mut self, seconds: u32) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        self.privacy_asked
            .ask(DEFAULT_TIMER, &seconds.to_string(), Instant::now());
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            match client.set_default_disappearing_mode(seconds).await {
                Ok(()) => {
                    let _ = inputs.send(Input::DefaultTimer(seconds));
                }
                Err(error) => {
                    let _ =
                        inputs.send(Input::Error(format!("Couldn't change the timer: {error}")));
                    let _ = inputs.send(Input::PrivacyRefused {
                        category: DEFAULT_TIMER.to_owned(),
                        value: seconds.to_string(),
                    });
                }
            }
            refetch_privacy(&client, &inputs).await;
        });
    }

    pub(super) fn set_link_previews_off(&mut self, off: bool) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let _ = self
            .store
            .set_meta(LINK_PREVIEWS_OFF, if off { "1" } else { "0" });
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            if let Err(error) = client
                .app_state_settings()
                .set_link_previews_disabled(off)
                .await
            {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't change link previews: {error}"
                )));
            }
            refetch_privacy(&client, &inputs).await;
        });
    }
}

/// What WhatsApp holds now, after a change went through or didn't.
pub(super) async fn refetch_privacy(client: &Client, inputs: &mpsc::UnboundedSender<Input>) {
    if let Ok(response) = client.fetch_privacy_settings().await {
        let settings = response
            .settings
            .into_iter()
            .map(|setting| {
                (
                    setting.category.as_str().to_owned(),
                    setting.value.as_str().to_owned(),
                )
            })
            .collect();
        let _ = inputs.send(Input::Privacy(settings));
    }
}

/// `<privacy><list dhash=…><user jid=…/>…</list></privacy>`: the hash
/// and the people.
fn parse_list(node: &whatsapp_rust::wacore_binary::Node) -> (String, Vec<String>) {
    let list = node
        .get_optional_child("privacy")
        .and_then(|privacy| privacy.get_optional_child("list"))
        .or_else(|| node.get_optional_child("list"));
    let Some(list) = list else {
        return (String::new(), Vec::new());
    };
    let dhash = list
        .attrs()
        .optional_string("dhash")
        .map(|hash| hash.to_string())
        .unwrap_or_default();
    let people = list
        .get_children_by_tag("user")
        .filter_map(|user| {
            let mut attrs = user.attrs();
            attrs
                .optional_string("pn_jid")
                .or_else(|| attrs.optional_string("jid"))
                .map(|jid| jid.to_string())
        })
        .collect();
    (dhash, people)
}

#[cfg(test)]
mod tests {
    use super::{PrivacyAsked, SETTLES};
    use std::time::{Duration, Instant};
    use whatsapp_rust::NodeBuilder;

    fn told(value: &str) -> Vec<(String, String)> {
        vec![
            ("last".to_owned(), "none".to_owned()),
            ("messages".to_owned(), value.to_owned()),
        ]
    }

    #[test]
    fn a_setting_just_changed_stands_over_an_older_answer() {
        let mut asked = PrivacyAsked::default();
        let start = Instant::now();
        asked.ask("messages", "contacts", start);
        asked.ask("messages", "all", start + Duration::from_secs(1));

        // The answer to the first change, after the second.
        let mut settings = told("contacts");
        assert!(asked.settle(&mut settings, start + Duration::from_secs(2)));
        assert_eq!(settings, told("all"));

        // Its own answer says the same: nothing to ask again.
        assert!(!asked.settle(&mut settings, start + Duration::from_secs(3)));

        // Changed on the phone, later: that is what holds.
        let mut settings = told("contacts");
        assert!(!asked.settle(&mut settings, start + Duration::from_secs(1) + SETTLES));
        assert_eq!(settings, told("contacts"));
    }

    #[test]
    fn a_setting_whatsapp_refuses_goes_back() {
        let mut asked = PrivacyAsked::default();
        let start = Instant::now();
        asked.ask("messages", "contacts", start);
        // The refusal of one asked for before it doesn't concern it.
        asked.refused("messages", "all");
        let mut settings = told("all");
        assert!(asked.settle(&mut settings, start));
        assert_eq!(settings, told("contacts"));

        asked.refused("messages", "contacts");
        let mut settings = told("all");
        assert!(!asked.settle(&mut settings, start));
        assert_eq!(settings, told("all"));
    }

    #[test]
    fn reads_the_hash_and_the_people() {
        let node = NodeBuilder::new("iq")
            .children([NodeBuilder::new("privacy")
                .children([NodeBuilder::new("list")
                    .attr("name", "last")
                    .attr("dhash", "abc")
                    .children([
                        NodeBuilder::new("user")
                            .attr("jid", "1@lid")
                            .attr("pn_jid", "90555@s.whatsapp.net")
                            .build(),
                        NodeBuilder::new("user")
                            .attr("jid", "90666@s.whatsapp.net")
                            .build(),
                    ])
                    .build()])
                .build()])
            .build();
        let (dhash, people) = super::parse_list(&node);
        assert_eq!(dhash, "abc");
        assert_eq!(people, ["90555@s.whatsapp.net", "90666@s.whatsapp.net"]);
    }
}
