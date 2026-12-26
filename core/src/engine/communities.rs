//! Communities, as WhatsApp shows them: a community's announcements, the
//! groups we are in and those we can join (with how many are in each), its
//! description and members (its owner and admins), a group's preview before
//! joining it, joining it, making a community, adding groups to one, and
//! leaving one. What the server said last is kept, so a community shows at
//! once and the server's answer then replaces it.

use super::*;
use whatsapp_rust::wacore::iq::groups::ParticipantType;
use whatsapp_rust::{CommunityError, CreateCommunityOptions, GroupDescription};

/// One of a community's groups, as its page lists it.
#[derive(Debug, Clone, Default, Serialize, serde::Deserialize)]
pub(super) struct CommunityGroup {
    pub id: String,
    pub name: String,
    /// How many are in it; 0 when the server didn't say.
    pub members: u32,
    /// We are in it (worked out when sent, from the groups we are in).
    pub joined: bool,
    /// Its announcements group.
    pub announcement: bool,
}

/// One of a community's members, as its info lists them.
#[derive(Debug, Clone, Default, Serialize, serde::Deserialize)]
pub(super) struct CommunityMember {
    pub id: String,
    pub name: String,
    /// `owner`, `admin` or `member`.
    pub role: String,
    pub me: bool,
    pub saved: bool,
    /// "+905551234567", or their "@username" when no number is known.
    pub detail: String,
}

/// A community as its page and its info show it.
#[derive(Debug, Clone, Default, Serialize, serde::Deserialize)]
pub(super) struct CommunityView {
    pub community: String,
    pub name: String,
    pub description: String,
    /// Its announcements group, which every member is in.
    pub announcement: String,
    /// Every group the server lists (the announcements group first).
    pub groups: Vec<CommunityGroup>,
    pub members: Vec<CommunityMember>,
    /// We own or run it: we add members and groups.
    pub admin: bool,
    /// Members may add groups of their own.
    pub member_groups: bool,
    /// The server's answer is in (not only what was kept).
    #[serde(skip_deserializing)]
    pub complete: bool,
}

/// A group and the community it is in, for showing it as WhatsApp does
/// (in the search, say) even once it was left.
#[derive(Debug, Clone, Default, Serialize)]
pub(super) struct CommunityLink {
    pub chat: String,
    pub community: String,
    pub name: String,
}

/// What a group of a community shows before joining it.
#[derive(Debug, Default)]
pub(super) struct GroupPreview {
    pub name: String,
    pub description: String,
    pub created: i64,
    pub size: u32,
    /// A few of its members (their pictures go on the preview).
    pub faces: Vec<Jid>,
}

/// What the server said about a community, from the background.
#[derive(Debug, Default)]
pub(super) struct Fetched {
    /// (group, name, members, announcement); None when not listed.
    pub groups: Option<Vec<(Jid, String, u32, bool)>>,
    pub name: Option<String>,
    pub description: Option<String>,
    /// (member as a phone number when known, role, username).
    pub members: Option<Vec<(Jid, &'static str, String)>>,
    pub member_groups: bool,
}

/// The answers of community actions, back on the engine's thread.
#[derive(Debug)]
pub(super) enum CommunityInput {
    Fetched {
        community: String,
        fetched: Fetched,
    },
    Preview {
        community: String,
        group: String,
        found: Result<GroupPreview, String>,
    },
    Joined {
        community: String,
        group: String,
        pending: bool,
    },
    Created {
        id: String,
        name: String,
    },
    Left {
        community: String,
    },
    /// The groups we are in changed: listed again.
    Changed,
}

/// How long a community's page waits for the server before it shows what
/// was kept as all there is.
const FETCH_TIMEOUT: std::time::Duration = std::time::Duration::from_secs(20);

fn kept_key(community: &str) -> String {
    format!("{community}#community")
}

impl Engine {
    /// A community's page and info: what was kept at once, then the
    /// server's answer.
    pub(super) fn get_community(&mut self, community: String) {
        let view = self.kept_community(&community);
        self.emit_community(view);
        let (Some(client), Ok(jid)) = (self.client.clone(), community.parse::<Jid>()) else {
            return;
        };
        if !self.connected {
            return;
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let fetched = tokio::time::timeout(FETCH_TIMEOUT, fetch_community(&client, &jid))
                .await
                .unwrap_or_default();
            let _ = inputs.send(Input::Community(CommunityInput::Fetched {
                community,
                fetched,
            }));
        });
    }

    /// What was kept of a community, with the names and our groups as they
    /// are now; the bare community (its name, our groups in it) when nothing
    /// was kept yet.
    fn kept_community(&self, community: &str) -> CommunityView {
        let mut view = self
            .store
            .chat_details(&kept_key(community))
            .and_then(|json| serde_json::from_str::<CommunityView>(&json).ok())
            .unwrap_or_default();
        view.community = community.to_owned();
        let ours = self.store.groups().unwrap_or_default();
        if let Some(group) = ours.iter().find(|group| group.id == community)
            && !group.name.is_empty()
        {
            view.name = group.name.clone();
        }
        // Our groups in it that the kept list lacks (joined since, say).
        for group in ours.iter().filter(|group| group.community == community) {
            if group.announcement {
                view.announcement = group.id.clone();
            }
            if !view.groups.iter().any(|known| known.id == group.id) {
                view.groups.push(CommunityGroup {
                    id: group.id.clone(),
                    name: group.name.clone(),
                    members: 0,
                    joined: true,
                    announcement: group.announcement,
                });
            }
        }
        for group in &mut view.groups {
            group.joined = ours.iter().any(|ours| ours.id == group.id);
            if group.announcement {
                view.announcement = group.id.clone();
            }
        }
        for member in &mut view.members {
            member.name = self.name_of(&member.id);
            member.me = self.is_me(&member.id);
            member.saved = self.store.contact(&member.id).is_some();
        }
        view.admin = view
            .members
            .iter()
            .any(|member| member.me && member.role != "member");
        sort_community(&mut view);
        view
    }

    fn emit_community(&self, view: CommunityView) {
        self.emit.emit(&Event::Community { community: &view });
    }

    /// The community's groups and info, asked of the server in the
    /// background: kept, and sent, when they come.
    pub(super) fn fetch_community_quietly(&self, community: &str) {
        let (Some(client), Ok(jid)) = (self.client.clone(), community.parse::<Jid>()) else {
            return;
        };
        let inputs = self.inputs.clone();
        let community = community.to_owned();
        tokio::spawn(async move {
            let fetched = tokio::time::timeout(FETCH_TIMEOUT, fetch_community(&client, &jid))
                .await
                .unwrap_or_default();
            let _ = inputs.send(Input::Community(CommunityInput::Fetched {
                community,
                fetched,
            }));
        });
    }

    /// Which community each group is in: from the history (groups left
    /// included) and from each community's own list of groups.
    pub(super) fn community_links(&self, ours: &[Group]) -> Vec<CommunityLink> {
        let name_of = |community: &str| {
            ours.iter()
                .find(|group| group.id == community && !group.name.is_empty())
                .map(|group| group.name.clone())
                .or_else(|| {
                    self.store
                        .chat_details(&kept_key(community))
                        .and_then(|json| serde_json::from_str::<CommunityView>(&json).ok())
                        .map(|view| view.name)
                        .filter(|name| !name.is_empty())
                })
                .unwrap_or_else(|| self.store.chat_name(community))
        };
        let mut links: std::collections::HashMap<String, String> = self
            .store
            .chat_parents()
            .unwrap_or_default()
            .into_iter()
            .collect();
        for community in ours.iter().filter(|group| group.is_community) {
            if let Some(view) = self
                .store
                .chat_details(&kept_key(&community.id))
                .and_then(|json| serde_json::from_str::<CommunityView>(&json).ok())
            {
                for group in view.groups {
                    links.insert(group.id, community.id.clone());
                }
            }
        }
        for group in ours.iter().filter(|group| !group.community.is_empty()) {
            links.insert(group.id.clone(), group.community.clone());
        }
        let mut names = std::collections::HashMap::new();
        links
            .into_iter()
            .map(|(chat, community)| {
                let name = names
                    .entry(community.clone())
                    .or_insert_with(|| name_of(&community))
                    .clone();
                CommunityLink {
                    chat,
                    community,
                    name,
                }
            })
            .collect()
    }

    /// The server's answer about a community: kept, then sent.
    fn community_fetched(&mut self, community: String, fetched: Fetched) {
        let mut view = self.kept_community(&community);
        view.complete = true;
        if let Some(name) = fetched.name.filter(|name| !name.is_empty()) {
            view.name = name;
        }
        if let Some(description) = fetched.description {
            view.description = description;
        }
        view.member_groups = fetched.member_groups;
        if let Some(groups) = fetched.groups {
            view.groups = groups
                .into_iter()
                .map(|(jid, name, members, announcement)| CommunityGroup {
                    id: self.chat_id(&jid),
                    name,
                    members,
                    joined: false,
                    announcement,
                })
                .collect();
        }
        if let Some(members) = fetched.members {
            view.members = members
                .into_iter()
                .map(|(jid, role, username)| {
                    let id = self.chat_id(&jid);
                    CommunityMember {
                        detail: id
                            .strip_suffix("@s.whatsapp.net")
                            .map(|user| format!("+{user}"))
                            .or_else(|| (!username.is_empty()).then(|| format!("@{username}")))
                            .unwrap_or_default(),
                        id,
                        name: String::new(),
                        role: role.to_owned(),
                        me: false,
                        saved: false,
                    }
                })
                .collect();
        }
        if let Ok(json) = serde_json::to_string(&view) {
            let _ = self.store.set_chat_details(&kept_key(&community), &json);
        }
        // Names, our groups and our role as they are now.
        let mut view = self.kept_community(&community);
        view.complete = true;
        self.emit_community(view);
        // Its groups, those we left included, now known to be its.
        self.emit_communities();
    }

    /// The groups a community's group belongs with, for its info: the
    /// community, its name and how many groups it has.
    pub(super) fn community_of(&self, group: &str) -> Option<(String, String, usize, bool)> {
        let ours = self.store.groups().unwrap_or_default();
        let found = ours.iter().find(|candidate| candidate.id == group)?;
        if found.community.is_empty() {
            return None;
        }
        let view = self.kept_community(&found.community);
        Some((
            found.community.clone(),
            view.name,
            view.groups.len(),
            found.announcement,
        ))
    }

    /// What one of a community's groups shows before joining it.
    pub(super) fn community_group_preview(&mut self, community: String, group: String) {
        let (Some(client), Ok(parent), Ok(jid)) = (
            self.client.clone(),
            community.parse::<Jid>(),
            group.parse::<Jid>(),
        ) else {
            return self.community_input(CommunityInput::Preview {
                community,
                group,
                found: Err("Not connected to WhatsApp".to_owned()),
            });
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let found = client
                .community()
                .query_linked_group(parent, jid)
                .await
                .map(|metadata| GroupPreview {
                    name: metadata.subject.clone().unwrap_or_default(),
                    description: metadata.description.clone().unwrap_or_default(),
                    created: metadata.creation_time.unwrap_or(0) as i64,
                    size: metadata
                        .participant_count
                        .unwrap_or(metadata.participants.len() as u32),
                    faces: metadata
                        .participants
                        .iter()
                        .take(3)
                        .map(|member| member.phone_number.clone().unwrap_or(member.jid.clone()))
                        .collect(),
                })
                .map_err(|error| error.to_string());
            let _ = inputs.send(Input::Community(CommunityInput::Preview {
                community,
                group,
                found,
            }));
        });
    }

    /// Joins one of a community's groups.
    pub(super) fn join_community_group(&mut self, community: String, group: String) {
        let (Some(client), Ok(parent), Ok(jid)) = (
            self.client.clone(),
            community.parse::<Jid>(),
            group.parse::<Jid>(),
        ) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client.community().join_subgroup(parent, jid).await {
                Ok(_) => CommunityInput::Joined {
                    community,
                    group,
                    pending: false,
                },
                Err(CommunityError::MembershipApprovalRequired(_)) => CommunityInput::Joined {
                    community,
                    group,
                    pending: true,
                },
                Err(error) => {
                    let _ = inputs.send(Input::Error(format!("Couldn't join the group: {error}")));
                    return;
                }
            };
            let _ = inputs.send(Input::Community(input));
        });
    }

    /// Makes a community (with its announcements group); answered with a
    /// `community_created` event once the server has it.
    pub(super) fn create_community(&mut self, name: String, description: String) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let options = match CreateCommunityOptions::new(name.trim()) {
            Ok(options) => options,
            Err(error) => return self.error(&format!("Couldn't create the community: {error}")),
        };
        let options = match description.trim() {
            "" => options,
            text => match GroupDescription::new(text) {
                Ok(description) => options.with_description(description),
                Err(error) => {
                    return self.error(&format!("Couldn't create the community: {error}"));
                }
            },
        };
        let inputs = self.inputs.clone();
        let name = name.trim().to_owned();
        tokio::spawn(async move {
            let input = match client.community().create(options).await {
                Ok(created) => Input::Community(CommunityInput::Created {
                    id: created.metadata.id.to_non_ad_string(),
                    name,
                }),
                // Made, but its description didn't go through: still made.
                Err(CommunityError::ConfigurationFailed { created_jid, .. }) => {
                    Input::Community(CommunityInput::Created {
                        id: created_jid.to_non_ad_string(),
                        name,
                    })
                }
                Err(error) => Input::Error(format!("Couldn't create the community: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// A new group in a community, named `name`, with only us in it.
    pub(super) fn create_community_group(&mut self, community: String, name: String) {
        let (Some(client), Ok(parent)) = (self.client.clone(), community.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client
                .community()
                .create_subgroup(name.trim(), &[], parent)
                .await
            {
                Ok(created) => Input::Community(CommunityInput::Joined {
                    community,
                    group: created.metadata.id.to_non_ad_string(),
                    pending: false,
                }),
                Err(error) => Input::Error(format!("Couldn't create the group: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// Adds groups we run to a community.
    pub(super) fn link_community_groups(&mut self, community: String, groups: Vec<String>) {
        let (Some(client), Ok(parent)) = (self.client.clone(), community.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let jids: Vec<Jid> = groups
            .iter()
            .filter_map(|group| group.parse().ok())
            .collect();
        if jids.is_empty() {
            return;
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            match client
                .community()
                .link_subgroups(parent.clone(), &jids)
                .await
            {
                Ok(result) if result.failed_groups.is_empty() => {
                    let _ = inputs.send(Input::Notice(if result.linked_jids.len() == 1 {
                        "Group added to the community".to_owned()
                    } else {
                        format!("{} groups added to the community", result.linked_jids.len())
                    }));
                }
                Ok(result) => {
                    let _ = inputs.send(Input::Error(format!(
                        "WhatsApp didn't add {} of the groups",
                        result.failed_groups.len()
                    )));
                }
                Err(error) => {
                    let _ = inputs.send(Input::Error(format!("Couldn't add the groups: {error}")));
                }
            }
            let _ = inputs.send(Input::Community(CommunityInput::Changed));
            let fetched = fetch_community(&client, &parent).await;
            let _ = inputs.send(Input::Community(CommunityInput::Fetched {
                community,
                fetched,
            }));
        });
    }

    /// Leaves a community: its groups we are in, then the community itself
    /// (and with it its announcements), as WhatsApp's Exit community does.
    pub(super) fn exit_community(&mut self, community: String) {
        let (Some(client), Ok(parent)) = (self.client.clone(), community.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let ours: Vec<Jid> = self
            .store
            .groups()
            .unwrap_or_default()
            .into_iter()
            .filter(|group| group.community == community && !group.announcement)
            .filter_map(|group| group.id.parse().ok())
            .collect();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let groups = client.groups();
            for group in ours {
                if let Err(error) = groups.leave(group.clone()).await {
                    log::info!("community group {group} not left: {error}");
                }
            }
            let input = match groups.leave(parent).await {
                Ok(()) => Input::Community(CommunityInput::Left { community }),
                Err(error) => Input::Error(format!("Couldn't exit the community: {error}")),
            };
            let _ = inputs.send(input);
            let _ = inputs.send(Input::Community(CommunityInput::Changed));
        });
    }

    pub(super) fn community_input(&mut self, input: CommunityInput) {
        match input {
            CommunityInput::Fetched { community, fetched } => {
                self.community_fetched(community, fetched);
            }
            CommunityInput::Preview {
                community,
                group,
                found,
            } => {
                let (preview, error) = match found {
                    Ok(preview) => (preview, String::new()),
                    Err(error) => {
                        log::info!("community group not previewed: {error}");
                        (
                            GroupPreview::default(),
                            "Couldn't load the group".to_owned(),
                        )
                    }
                };
                let faces: Vec<String> =
                    preview.faces.iter().map(|jid| self.chat_id(jid)).collect();
                self.emit.emit(&Event::CommunityGroupPreview {
                    community: &community,
                    group: &group,
                    name: &preview.name,
                    description: &preview.description,
                    created: preview.created,
                    size: preview.size,
                    faces: &faces,
                    error: &error,
                });
            }
            CommunityInput::Joined {
                community,
                group,
                pending,
            } => {
                self.emit.emit(&Event::CommunityGroupJoined {
                    community: &community,
                    group: &group,
                    pending,
                });
                self.refresh_lists();
            }
            CommunityInput::Created { id, name } => {
                self.emit.emit(&Event::CommunityCreated {
                    community: &id,
                    name: &name,
                });
                self.refresh_lists();
            }
            CommunityInput::Left { community } => {
                self.emit.emit(&Event::CommunityLeft {
                    community: &community,
                });
            }
            CommunityInput::Changed => self.refresh_lists(),
        }
    }
}

/// What the server says about a community: its groups (and how many are
/// in each) and its info (name, description, owner and admins), asked side
/// by side. A part that fails is left out; what was kept then stands.
async fn fetch_community(client: &Arc<Client>, community: &Jid) -> Fetched {
    let tools = client.community();
    let group_tools = client.groups();
    let (groups, metadata) = tokio::join!(
        tools.get_subgroups(community),
        group_tools.fetch_metadata(community)
    );
    let mut fetched = Fetched::default();
    match groups {
        Ok(groups) => {
            // Counts the listing left out, asked for once.
            let counts = if groups.iter().any(|group| group.participant_count.is_none()) {
                tools
                    .get_subgroup_participant_counts(community)
                    .await
                    .unwrap_or_default()
            } else {
                Vec::new()
            };
            fetched.groups = Some(
                groups
                    .into_iter()
                    .map(|group| {
                        let members = group.participant_count.unwrap_or_else(|| {
                            counts
                                .iter()
                                .find(|(jid, _)| *jid == group.id)
                                .map_or(0, |(_, count)| *count)
                        });
                        (group.id, group.subject, members, group.is_default_sub_group)
                    })
                    .collect(),
            );
        }
        Err(error) => log::info!("community groups not listed: {error}"),
    }
    match metadata {
        Ok(metadata) => {
            fetched.name = metadata.subject.clone();
            fetched.description = Some(metadata.description.clone().unwrap_or_default());
            fetched.member_groups = metadata.allow_non_admin_sub_group_creation;
            let creator = metadata.creator.clone();
            fetched.members = Some(
                metadata
                    .participants
                    .into_iter()
                    .map(|member| {
                        let owner = matches!(member.participant_type, ParticipantType::SuperAdmin)
                            || creator.as_ref().is_some_and(|creator| {
                                creator.user == member.jid.user
                                    || member
                                        .phone_number
                                        .as_ref()
                                        .is_some_and(|phone| phone.user == creator.user)
                            });
                        let role = if owner {
                            "owner"
                        } else if matches!(member.participant_type, ParticipantType::Admin) {
                            "admin"
                        } else {
                            "member"
                        };
                        let username = member
                            .username
                            .map(|name| name.to_string())
                            .unwrap_or_default();
                        (member.phone_number.unwrap_or(member.jid), role, username)
                    })
                    .collect(),
            );
        }
        Err(error) => log::info!("community info not fetched: {error}"),
    }
    fetched
}

/// Its groups: the announcements group first, then ours, then the rest by
/// how many are in them; its members: us, the owner, the admins, then the
/// rest by name.
fn sort_community(view: &mut CommunityView) {
    view.groups.sort_by(|a, b| {
        b.announcement
            .cmp(&a.announcement)
            .then(b.joined.cmp(&a.joined))
            .then(b.members.cmp(&a.members))
            .then(a.name.to_lowercase().cmp(&b.name.to_lowercase()))
    });
    let rank = |role: &str| match role {
        "owner" => 0,
        "admin" => 1,
        _ => 2,
    };
    view.members.sort_by(|a, b| {
        b.me.cmp(&a.me)
            .then(rank(&a.role).cmp(&rank(&b.role)))
            .then(b.saved.cmp(&a.saved))
            .then(a.name.to_lowercase().cmp(&b.name.to_lowercase()))
    });
}

#[cfg(test)]
mod tests {
    use super::*;

    fn group(id: &str, members: u32, joined: bool, announcement: bool) -> CommunityGroup {
        CommunityGroup {
            id: id.to_owned(),
            name: id.to_owned(),
            members,
            joined,
            announcement,
        }
    }

    #[test]
    fn announcements_then_ours_then_the_biggest() {
        let mut view = CommunityView {
            groups: vec![
                group("small", 5, false, false),
                group("ours", 3, true, false),
                group("news", 900, true, true),
                group("big", 300, false, false),
            ],
            ..CommunityView::default()
        };
        sort_community(&mut view);
        let order: Vec<&str> = view.groups.iter().map(|group| group.id.as_str()).collect();
        assert_eq!(order, ["news", "ours", "big", "small"]);
    }

    #[test]
    fn members_us_then_owner_then_admins() {
        let member = |name: &str, role: &str, me: bool| CommunityMember {
            id: name.to_owned(),
            name: name.to_owned(),
            role: role.to_owned(),
            me,
            ..CommunityMember::default()
        };
        let mut view = CommunityView {
            members: vec![
                member("zed", "member", false),
                member("ann", "admin", false),
                member("me", "member", true),
                member("own", "owner", false),
            ],
            ..CommunityView::default()
        };
        sort_community(&mut view);
        let order: Vec<&str> = view
            .members
            .iter()
            .map(|member| member.id.as_str())
            .collect();
        assert_eq!(order, ["me", "own", "ann", "zed"]);
    }

    #[test]
    fn kept_views_survive_a_round_trip_without_their_completeness() {
        let view = CommunityView {
            community: "1@g.us".to_owned(),
            name: "Uni".to_owned(),
            complete: true,
            groups: vec![group("2@g.us", 4, true, false)],
            ..CommunityView::default()
        };
        let back: CommunityView =
            serde_json::from_str(&serde_json::to_string(&view).unwrap()).unwrap();
        assert_eq!(back.name, "Uni");
        assert_eq!(back.groups[0].members, 4);
        assert!(!back.complete);
    }
}
