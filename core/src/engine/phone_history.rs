//! Older messages from the phone, asked for as WhatsApp asks for them.

use super::*;

/// How many messages the phone is asked for at a time, as WhatsApp asks.
const HISTORY_PAGE: i32 = 50;

impl Engine {
    pub(super) fn fetch_history(&mut self, chat: String) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.emit.emit(&Event::HistoryRequested {
                chat: &chat,
                asked: false,
            });
        };
        let Some((oldest, from_me, ts)) = self.store.oldest_message(&chat) else {
            return self.emit.emit(&Event::HistoryRequested {
                chat: &chat,
                asked: false,
            });
        };
        if !self.connected {
            return self.emit.emit(&Event::HistoryRequested {
                chat: &chat,
                asked: false,
            });
        }
        let inputs = self.inputs.clone();
        // The phone names the request in its answer: an answer without a
        // single message still says which chat has nothing older.
        let request = client.generate_message_id();
        self.history_asked.insert(request.to_string(), chat.clone());
        tokio::spawn(async move {
            if let Err(error) = client
                .fetch_message_history_with_id(
                    &jid,
                    &oldest,
                    from_me,
                    ts * 1000,
                    HISTORY_PAGE,
                    &request,
                )
                .await
            {
                log::info!("older messages not asked for: {error}");
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't ask your phone for older messages: {error}"
                )));
            }
        });
        self.emit.emit(&Event::HistoryRequested {
            chat: &chat,
            asked: true,
        });
    }
}

impl Engine {
    /// The phone answered the request for older messages in `chat`, with
    /// new ones for the chats in `filled`: whether that was all it has. So
    /// it is when it said so, and when nothing came that wasn't here.
    pub(super) fn nothing_older(&self, chat: &str, filled: &[String]) -> bool {
        self.store.history_whole(chat) || !filled.iter().any(|with| with == chat)
    }
}

/// Away this long (closed, asleep, offline), each chat's first new message
/// afterwards has the phone asked for what came before it.
const CATCH_UP_AFTER: i64 = 10 * 60;
/// The minute ticks come at most this far apart while the computer is awake.
const ASLEEP_AFTER: i64 = 3 * 60;
/// How long after coming back a chat's first new message still asks.
const CATCH_UP_FOR: i64 = 24 * 60 * 60;
/// At most this many pages a chat, going back into the time away.
const CATCH_UP_ROUNDS: u8 = 5;
/// The last moment we were known to be online (seconds since 1970), kept
/// across runs: a start after time closed catches up too.
pub(super) const ONLINE_UNTIL: &str = "online_until";

/// Per-chat catch-up state: rounds asked, the upper bound `before` of the
/// page awaited, and the oldest message actually delivered in that page so
/// an earlier pre-sleep message already in the archive can't skip a gap.
struct CatchUpChat {
    rounds: u8,
    before: i64,
    waiting: bool,
    round_count: u32,
    round_oldest: Option<(String, bool, i64)>,
}

/// Catching up after time away (see [`Engine::catch_up_on`]).
pub(super) struct CatchUp {
    /// When we went away, and when we came back.
    since: i64,
    until: i64,
    /// The chats asked about.
    asked: HashMap<String, CatchUpChat>,
}

impl Engine {
    /// Where the last run left off: away since then. None for a fresh
    /// archive, whose first sync brings everything.
    pub(super) fn away_since_last_run(store: &Store) -> Option<i64> {
        match store.meta(ONLINE_UNTIL).and_then(|at| at.parse().ok()) {
            Some(at) => Some(at),
            // Before this was kept: as if away for a day.
            None if !store.is_empty() => Some(now() - CATCH_UP_FOR),
            None => None,
        }
    }

    /// Going away (asleep, disconnected), unless already away: from the last
    /// moment known online, since after a sleep the connection is only seen
    /// to be gone on waking.
    pub(super) fn went_offline(&mut self) {
        if self.offline_since.is_none() {
            self.offline_since = Some(if self.online_at > 0 {
                self.online_at
            } else {
                now()
            });
        }
    }

    /// Still online, noted each minute: a run that ends (closed, crashed)
    /// leaves when it was last online. Ticks far apart mean the computer
    /// slept in between with the connection thought up: that was time away.
    pub(super) fn still_online(&mut self) {
        if !self.connected {
            return;
        }
        let at = now();
        if self.online_at > 0 && at - self.online_at > ASLEEP_AFTER {
            self.went_offline();
            self.back_online();
            return;
        }
        self.online_at = at;
        let _ = self.store.set_meta(ONLINE_UNTIL, &at.to_string());
    }

    /// Connected again. Away long enough, the chats catch up as they get
    /// new messages: WhatsApp's server can hand back an empty queue of what
    /// came meanwhile (seen after a night's hibernate) while the phone has
    /// every message.
    pub(super) fn back_online(&mut self) {
        let back = now();
        self.online_at = back;
        let _ = self.store.set_meta(ONLINE_UNTIL, &back.to_string());
        let Some(since) = self.offline_since.take() else {
            return;
        };
        if back - since < CATCH_UP_AFTER {
            return;
        }
        log::info!(
            "back after {} min away: chats catch up from the phone as they get new messages",
            (back - since) / 60
        );
        self.catch_up = Some(CatchUp {
            since,
            until: back,
            asked: HashMap::new(),
        });
    }

    /// A new message came: the first in its chat since coming back asks the
    /// phone for the messages before it, which fills whatever was missed.
    /// Those already here are skipped as they come.
    pub(super) fn catch_up_on(&mut self, chat: &str, id: &str, from_me: bool, ts: i64) {
        if self.client.is_none() || chat.parse::<Jid>().is_err() {
            return;
        }
        let Some(catch_up) = &mut self.catch_up else {
            return;
        };
        if now() - catch_up.until > CATCH_UP_FOR {
            self.catch_up = None;
            return;
        }
        if chat == STATUS_CHAT || ts < catch_up.since || catch_up.asked.contains_key(chat) {
            return;
        }
        catch_up.asked.insert(
            chat.to_owned(),
            CatchUpChat {
                rounds: 1,
                before: ts,
                waiting: true,
                round_count: 0,
                round_oldest: None,
            },
        );
        log::info!("catching up a chat from the phone");
        self.ask_for_missed(chat, id, from_me, ts, 1);
    }

    /// Notes a message delivered by the phone's history response for a chat
    /// currently being caught up, so multi-page pagination anchors on the
    /// oldest message of *this* round rather than an older pre-sleep message.
    pub(super) fn catch_up_saw(
        &mut self,
        chat: &str,
        id: &str,
        from_me: bool,
        ts: i64,
        kind: &str,
    ) {
        let Some(catch_up) = &mut self.catch_up else {
            return;
        };
        let Some(entry) = catch_up.asked.get_mut(chat) else {
            return;
        };
        if !entry.waiting || ts < catch_up.since || ts >= entry.before {
            return;
        }
        entry.round_count += 1;
        if kind != "system"
            && kind != "waiting"
            && entry
                .round_oldest
                .as_ref()
                .is_none_or(|(_, _, prev)| ts < *prev)
        {
            entry.round_oldest = Some((id.to_owned(), from_me, ts));
        }
    }

    /// A transient `fetch_message_history` failure rolls back the waiting
    /// entry so a subsequent message can retry.
    pub(super) fn catch_up_failed(&mut self, chat: &str, round: u8) {
        let Some(catch_up) = &mut self.catch_up else {
            return;
        };
        if let Some(entry) = catch_up.asked.get_mut(chat)
            && entry.rounds == round
            && entry.waiting
        {
            if round == 1 {
                catch_up.asked.remove(chat);
            } else {
                entry.waiting = false;
                entry.round_count = 0;
                entry.round_oldest = None;
            }
        }
    }

    fn ask_for_missed(&self, chat: &str, id: &str, from_me: bool, ts: i64, round: u8) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return;
        };
        let chat = chat.to_owned();
        let id = id.to_owned();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            if let Err(error) = client
                .fetch_message_history(&jid, &id, from_me, ts * 1000, HISTORY_PAGE)
                .await
            {
                log::info!("missed messages not asked for: {error}");
                let _ = inputs.send(Input::CatchUpFailed { chat, round });
            }
        });
    }

    /// The phone's history came in: the chats being caught up, to be shown
    /// again. A whole page from the time away means it may go further back:
    /// the page before it is asked for too.
    pub(super) fn caught_up(&mut self, chats: &[String]) -> Vec<String> {
        let Some(catch_up) = &mut self.catch_up else {
            return Vec::new();
        };
        let mut shown = Vec::new();
        let mut again = Vec::new();
        for chat in chats {
            let Some(entry) = catch_up.asked.get_mut(chat) else {
                continue;
            };
            if !entry.waiting {
                continue;
            }
            shown.push(chat.clone());
            entry.waiting = false;
            let count = entry.round_count;
            let oldest = entry.round_oldest.take();
            entry.round_count = 0;
            if count >= HISTORY_PAGE as u32
                && entry.rounds < CATCH_UP_ROUNDS
                && let Some((id, from_me, ts)) = oldest
                && ts < entry.before
            {
                entry.rounds += 1;
                entry.before = ts;
                entry.waiting = true;
                again.push((chat.clone(), id, from_me, ts, entry.rounds));
            }
        }
        for (chat, id, from_me, ts, round) in again {
            self.ask_for_missed(&chat, &id, from_me, ts, round);
        }
        shown
    }
}
