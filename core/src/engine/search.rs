//! Searching the archive, in one chat or all of them.

use super::*;
use crate::store::Only;

/// A message a search found.
#[derive(Debug, Serialize)]
pub(super) struct SearchHit {
    pub chat: String,
    pub chat_name: String,
    pub id: String,
    pub ts: i64,
    /// "You", or who wrote it in a group; empty in a direct chat.
    pub sender_name: String,
    /// What it says; its kind when it was found by its transcript.
    pub text: String,
    pub from_me: bool,
    /// Our message's ticks: 1 sent, 2 delivered, 3 read; 0 for others'.
    pub status: u8,
    /// A voice message or a round video found by its transcript: the app
    /// has the text.
    pub spoken: bool,
    /// A photo found by what is written in it, which `text` has a line of
    /// (or `things`, which are in it).
    pub in_photo: bool,
    /// The rest only of a search in one chat, whose rows show more. Whose it
    /// is, by id; empty for ours, and in a direct chat.
    pub sender: String,
    pub kind: String,
    /// In seconds.
    pub duration: u32,
    pub file_name: String,
    pub file_size: u64,
    /// The IBANs or e-mail addresses in it, when those were searched for.
    pub things: Vec<String>,
    /// What else it says then.
    pub rest: String,
}

/// A photo that wasn't read yet.
#[derive(Debug, Serialize)]
pub(super) struct PictureToRead {
    pub chat: String,
    pub id: String,
    pub path: String,
}

/// A search of all chats to be done again once the groups' members are known.
pub(super) struct WaitingSearch {
    pub query: String,
    pub limit: u32,
    pub people: Vec<String>,
    pub spoken: Vec<(String, String)>,
    pub filter: crate::store::OwnedSearchFilter,
}

/// How a message was found.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum By {
    /// What is written: its words, its caption, its file's name.
    Words,
    /// What is said in it.
    Voice,
    /// What is written in the photo.
    Photo,
}

/// The messages found in all these ways together, newest first; one found in
/// more than one of them once, in the first.
fn newest_of(
    ways: impl IntoIterator<Item = (Vec<crate::store::Found>, By)>,
    limit: usize,
) -> Vec<(crate::store::Found, By)> {
    let mut known: HashSet<(String, String)> = HashSet::new();
    let mut all = Vec::new();
    for (found, by) in ways {
        let new = |hit: &crate::store::Found| known.insert((hit.0.clone(), hit.1.clone()));
        all.extend(found.into_iter().filter(new).map(|hit| (hit, by)));
    }
    all.sort_by_key(|(hit, _)| std::cmp::Reverse(hit.2));
    all.truncate(limit);
    all
}

impl Engine {
    /// `people`: the contacts the app found by name, for the groups shared
    /// with them. `spoken`: the voice messages whose transcripts it found.
    pub(super) fn search(
        &mut self,
        query: &str,
        chat: Option<&str>,
        limit: u32,
        people: &[String],
        spoken: &[(String, String)],
        filter: crate::store::SearchFilter<'_>,
    ) {
        // Mentions are searched as they show, "@" and the name: each
        // person looked up once per search.
        let names = std::cell::RefCell::new(HashMap::<String, String>::new());
        let named = |text: &str, mentions: &[String]| {
            self.with_names_by(text, mentions, |jid| {
                names
                    .borrow_mut()
                    .entry(jid.to_string())
                    .or_insert_with(|| self.mentioned_as(jid))
                    .clone()
            })
        };
        let found = match self.find(query, chat, limit as usize, spoken, filter, named) {
            Ok(found) => found,
            Err(error) => {
                // Answered all the same: the app waits for it before it
                // asks for the next one.
                self.error(&format!("Search failed: {error}"));
                Vec::new()
            }
        };
        let places: Vec<(&str, &str)> = found
            .iter()
            .map(|(hit, _)| (hit.0.as_str(), hit.1.as_str()))
            .collect();
        let mut facts = self
            .store
            .found_facts(&places)
            .unwrap_or_default()
            .into_iter();
        // Only the search in one chat shows them by themselves.
        let only = filter
            .only
            .filter(|only| matches!(only, Only::Iban | Only::Email))
            .or(crate::iban::is_asked_for(query).then_some(Only::Iban))
            .filter(|_| chat.is_some());
        let mut things = only
            .and_then(|only| self.store.things_of(&places, only).ok())
            .unwrap_or_default()
            .into_iter();
        // A few chats and people have most of what is found: each name
        // looked up once.
        let mut chats = HashMap::<String, String>::new();
        let mut people_by_id = HashMap::<String, String>::new();
        let hits = found
            .into_iter()
            .map(|((chat, id, ts, from_me, sender, text, status), by)| {
                let (kind, duration, file_name, file_size) = facts.next().unwrap_or_default();
                let (things, they_are) = things.next().unwrap_or_default();
                SearchHit {
                    chat_name: chats
                        .entry(chat.clone())
                        .or_insert_with(|| self.store.chat_name(&chat))
                        .clone(),
                    sender_name: if from_me {
                        "You".to_owned()
                    } else if chat.ends_with("@g.us") && !sender.is_empty() {
                        people_by_id
                            .entry(sender.clone())
                            .or_insert_with(|| self.name_of(&sender))
                            .clone()
                    } else {
                        String::new()
                    },
                    sender: if from_me { String::new() } else { sender },
                    chat,
                    id,
                    ts,
                    text,
                    from_me,
                    status,
                    spoken: by == By::Voice,
                    in_photo: they_are || (by == By::Photo && things.list.is_empty()),
                    kind,
                    duration,
                    file_name,
                    file_size,
                    things: things.list,
                    rest: things.rest,
                }
            })
            .collect();
        let common = if chat.is_none() && !people.is_empty() {
            let shared = self.groups_with(people);
            if shared.is_none() {
                self.search_waiting = Some(WaitingSearch {
                    query: query.to_owned(),
                    limit,
                    people: people.to_vec(),
                    spoken: spoken.to_vec(),
                    filter: filter.to_owned(),
                });
                self.load_rosters();
            }
            shared.unwrap_or_default()
        } else {
            Vec::new()
        };
        self.emit.emit(&Event::SearchResults {
            query,
            chat,
            kind: filter.kind,
            sender: filter.sender,
            from_ts: filter.from_ts,
            only: filter.only,
            hits,
            common,
        });
    }

    /// The messages found in every way there is, newest first.
    fn find(
        &self,
        query: &str,
        chat: Option<&str>,
        limit: usize,
        spoken: &[(String, String)],
        filter: crate::store::SearchFilter<'_>,
        named: impl Fn(&str, &[String]) -> String,
    ) -> anyhow::Result<Vec<(crate::store::Found, By)>> {
        let store = &self.store;
        let among = match filter.only {
            Some(only) => {
                let rows = store.rows_with(only, chat, |id| self.is_me(id))?;
                Some(serde_json::to_string(&rows)?)
            }
            None => None,
        };
        let filter = crate::store::SearchFilter {
            among: among.as_deref(),
            ..filter
        };
        let found = store.search_filtered(query, chat, filter, limit, named)?;
        let spoken = store.voice_messages(spoken, chat, filter)?;
        let ibans = if crate::iban::is_asked_for(query) {
            store.messages_with_ibans(chat, filter, limit)?
        } else {
            Vec::new()
        };
        let photos = store.pictures_saying(query, chat, filter, limit)?;
        let ways = [
            (spoken, By::Voice),
            (ibans, By::Words),
            (found, By::Words),
            (photos, By::Photo),
        ];
        Ok(newest_of(ways, limit))
    }

    /// Photos for the app to read what is written in them.
    pub(super) fn send_pictures_to_read(&self, most: u32) {
        let pictures = self.store.pictures_to_read(most).unwrap_or_default();
        let pictures = pictures
            .into_iter()
            .map(|(chat, id, path)| PictureToRead { chat, id, path })
            .collect();
        self.emit.emit(&Event::PicturesToRead { pictures });
    }

    pub(super) fn picture_read(&self, chat: &str, id: &str, text: &str) {
        if let Err(error) = self.store.set_picture_text(chat, id, text) {
            log::warn!("what a photo says was not kept: {error}");
        }
    }

    /// The pictures and files of some of those found.
    pub(super) fn send_found_media(&self, chat: &str, ids: &[String]) {
        let items = self.store.attachments_of(chat, ids).unwrap_or_default();
        self.emit.emit(&Event::FoundMedia { chat, items });
    }

    /// The calendar in a chat's search: how much was said on each day of a
    /// month, and when the chat begins.
    pub(super) fn send_day_counts(&self, chat: &str, times: &[i64]) {
        self.emit.emit(&Event::DayCounts {
            chat,
            from: times.first().copied().unwrap_or(0),
            counts: self.store.counts_between(chat, times).unwrap_or_default(),
            first: self.store.first_message_at(chat).unwrap_or(0),
        });
    }

    /// The calendar in a chat's search: the message to go to for a day.
    pub(super) fn message_at(&self, chat: &str, ts: i64) {
        let id = self.store.message_at(chat, ts).unwrap_or_default();
        self.emit.emit(&Event::MessageAt { chat, id: &id });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn voice_messages_and_photos_go_among_the_others_by_time() {
        let hit = |id: &str, ts: i64| {
            let id = id.to_owned();
            (
                "1@g.us".to_owned(),
                id,
                ts,
                false,
                String::new(),
                String::new(),
                0,
            )
        };
        let found = newest_of(
            [
                (vec![hit("b", 20), hit("c", 30)], By::Voice),
                (vec![hit("d", 40), hit("b", 20), hit("a", 10)], By::Words),
                (vec![hit("d", 40), hit("e", 25), hit("c", 30)], By::Photo),
            ],
            4,
        );
        let ids: Vec<_> = found
            .iter()
            .map(|(hit, by)| (hit.1.as_str(), *by))
            .collect();
        assert_eq!(
            ids,
            [
                ("d", By::Words),
                ("c", By::Voice),
                ("e", By::Photo),
                ("b", By::Voice)
            ]
        );
    }
}
