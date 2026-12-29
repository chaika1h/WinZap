//! Our messages on their way. The library says one is sent once it is written
//! to the connection, also to one that is gone without having been noticed,
//! and when WhatsApp then turns the message down. So it keeps its clock, and
//! stays out of the archive's messages, until WhatsApp itself says it has it (or
//! somebody's receipt does). One written without a connection, or never
//! answered, goes once there is one again, under the same id, so nobody gets
//! it twice. What can be sent as it is waits in the archive's `outbox`, and
//! goes also after WinZap was closed meanwhile.

use super::sections::{MediaRequest, pending_media};
use super::*;

/// How often one is written, without an answer, before it is said not to
/// have been sent.
const TRIES: u8 = 3;
/// How long an answer may take while connected.
const ANSWER_WITHIN: Duration = Duration::from_secs(60);
/// One waiting longer than this (seconds) isn't sent by itself any more: what
/// was said may be long past.
const STALE: i64 = 24 * 3600;
/// Answers that came before the library said what they are to.
const ANSWERS_KEPT: usize = 64;

/// Where one of ours is.
#[derive(Clone, Copy, PartialEq)]
enum At {
    /// For a connection.
    Waiting,
    /// With the library, or its file with WhatsApp's server.
    Sending,
    /// Written to the connection; no answer yet.
    Written(Instant),
    /// Not sent, and not tried again by itself.
    Failed,
}

struct Going {
    /// As its bubble shows it.
    shown: Message,
    /// What is sent; none before its file is uploaded.
    wire: Option<Arc<wa::Message>>,
    with: With,
    at: At,
    tries: u8,
    offline_tries: u8,
    order: u64,
}

/// What a message needs besides itself.
#[derive(Default, Clone)]
pub(super) struct With {
    /// Its file, to upload.
    pub file: Option<Box<MediaRequest>>,
    /// Its link's large picture (base64), uploaded just before.
    pub picture: Option<String>,
    /// A file here that is the sticker or GIF it sends: a copy is kept.
    pub copy_of: Option<String>,
}

/// A change to a message of ours that is sent as a message of its own: made
/// here once WhatsApp has it.
pub(super) enum Change {
    Delete {
        chat: String,
        id: String,
        ours: bool,
    },
    Edit {
        chat: String,
        id: String,
        message: Box<wa::Message>,
    },
}

/// Files to one chat go in the order they were given, whichever is uploaded
/// first: each waits for the one before it to be written.
#[derive(Default)]
struct Turns(HashMap<String, tokio::sync::oneshot::Receiver<()>>);

pub(super) struct Turn {
    before: Option<tokio::sync::oneshot::Receiver<()>>,
    /// Dropped with this, sent or not, it lets the next one go.
    _done: tokio::sync::oneshot::Sender<()>,
}

impl Turns {
    fn take(&mut self, chat: &str) -> Turn {
        let (done, next) = tokio::sync::oneshot::channel();
        Turn {
            before: self.0.insert(chat.to_owned(), next),
            _done: done,
        }
    }
}

impl Turn {
    /// It is this one's.
    pub async fn come(&mut self) {
        if let Some(before) = self.before.take() {
            let _ = before.await;
        }
    }
}

fn remove_temporary(going: &Going) {
    if let Some(file) = &going.with.file
        && file.temporary
        && !file.path.is_empty()
    {
        let _ = std::fs::remove_file(&file.path);
    }
}

#[derive(Default)]
pub(super) struct Outbox {
    going: HashMap<String, Going>,
    turns: Turns,
    next: u64,
    changes: HashMap<String, (Change, Instant)>,
    /// WhatsApp's answers (a refusal's code) to what isn't known as written
    /// yet: they come ahead of what our own tasks say.
    answers: VecDeque<(String, Option<String>)>,
}

impl Outbox {
    pub fn clear(&mut self) {
        for going in self.going.values() {
            remove_temporary(going);
        }
        *self = Self::default();
    }

    /// A file's place among those to its chat.
    pub fn turn(&mut self, chat: &str) -> Turn {
        self.turns.take(chat)
    }

    pub fn holds(&self, id: &str) -> bool {
        self.going.contains_key(id)
    }

    /// A chat's, first to last.
    pub fn of_chat(&self, chat: &str) -> Vec<Message> {
        let mut going: Vec<&Going> = self
            .going
            .values()
            .filter(|going| going.shown.chat == chat)
            .collect();
        going.sort_by_key(|going| going.order);
        going.iter().map(|going| going.shown.clone()).collect()
    }

    /// Moves pending messages and edits/deletes from an alias id (`@lid`) to
    /// the phone-number id once the two are merged.
    pub fn rename_chat(&mut self, from: &str, into: &str) {
        if from == into {
            return;
        }
        for going in self.going.values_mut() {
            if going.shown.chat == from {
                going.shown.chat = into.to_owned();
            }
            if let Some(file) = &mut going.with.file
                && file.chat == from
            {
                file.chat = into.to_owned();
            }
        }
        for (change, _) in self.changes.values_mut() {
            match change {
                Change::Delete { chat, .. } | Change::Edit { chat, .. } if chat == from => {
                    *chat = into.to_owned();
                }
                _ => {}
            }
        }
    }

    /// The chat goes, and what waits in it.
    pub fn forget_chat(&mut self, chat: &str) {
        self.forget_chat_through(chat, None);
    }

    /// Drops waiting entries in `chat` up to `through` (or all when `None`).
    pub fn forget_chat_through(&mut self, chat: &str, through: Option<i64>) {
        let through = through.filter(|ts| *ts > 0);
        self.going.retain(|_, going| {
            let drop = going.shown.chat == chat && through.is_none_or(|ts| going.shown.ts <= ts);
            if drop {
                remove_temporary(going);
            }
            !drop
        });
    }

    fn answer(&mut self, id: &str) -> Option<Option<String>> {
        let at = self.answers.iter().position(|(of, _)| of == id)?;
        self.answers.remove(at).map(|(_, error)| error)
    }

    fn keep_answer(&mut self, id: &str, error: Option<&str>) {
        if self.answers.len() == ANSWERS_KEPT {
            self.answers.pop_front();
        }
        self.answers
            .push_back((id.to_owned(), error.map(str::to_owned)));
    }
}

/// A chat's messages with its unsent ones among them, each by its time.
pub(super) fn among(messages: &mut Vec<Message>, going: Vec<Message>) {
    for one in going {
        if messages.iter().any(|message| message.id == one.id) {
            continue;
        }
        let at = messages.partition_point(|message| message.ts <= one.ts);
        messages.insert(at, one);
    }
}

impl Engine {
    /// An id for a message, which needs no connection.
    pub(super) fn new_message_id(&self) -> String {
        let me = self.me.as_deref().and_then(|me| me.parse::<Jid>().ok());
        whatsapp_rust::wacore::request::RequestUtils::message_id_at(me.as_ref(), now() as u64)
    }

    /// The client, while something can be sent.
    fn sender(&self) -> Option<Arc<Client>> {
        self.client.clone().filter(|client| client.is_logged_in())
    }

    /// What waited when WinZap was closed, there again.
    pub(super) fn restore_outbox(&mut self) {
        for row in self.store.outbox().unwrap_or_default() {
            let wire = wa::Message::decode_from_slice(&row.proto).ok();
            let Some((wire, shown)) =
                wire.and_then(|wire| content(&wire).map(|shown| (wire, shown)))
            else {
                let _ = self.store.outbox_remove(&row.id);
                continue;
            };
            let mut shown = Message {
                id: row.id.clone(),
                chat: row.chat,
                from_me: true,
                ts: row.ts,
                status: 0,
                pending: true,
                failed: row.failed,
                ..shown
            };
            self.settle_quote(&mut shown);
            self.name_mentions(&mut shown);
            let order = self.outbox.next;
            self.outbox.next += 1;
            let at = if row.failed { At::Failed } else { At::Waiting };
            self.outbox.going.insert(
                row.id,
                Going {
                    shown,
                    wire: Some(Arc::new(wire)),
                    with: With::default(),
                    at,
                    tries: 0,
                    offline_tries: 0,
                    order,
                },
            );
        }
    }

    /// Shows a message of ours in its chat at once, with the clock, and has
    /// it wait to be sent (see [`Self::send_going`]).
    pub(super) fn begin_send(
        &mut self,
        mut shown: Message,
        wire: Option<Arc<wa::Message>>,
        with: With,
    ) {
        shown.from_me = true;
        shown.status = 0;
        shown.pending = true;
        self.settle_quote(&mut shown);
        self.name_mentions(&mut shown);
        self.emit.emit(&Event::Message { message: &shown });
        if let Some(wire) = &wire {
            self.keep_in_outbox(&shown, wire);
        }
        let order = self.outbox.next;
        self.outbox.next += 1;
        self.outbox.going.insert(
            shown.id.clone(),
            Going {
                shown,
                wire,
                with,
                at: At::Waiting,
                tries: 0,
                offline_tries: 0,
                order,
            },
        );
    }

    fn keep_in_outbox(&self, shown: &Message, wire: &wa::Message) {
        let kept = self
            .store
            .outbox_add(&shown.id, &shown.chat, shown.ts, &wire.encode_to_vec());
        if let Err(error) = kept {
            log::warn!("a message to send not kept: {error}");
        }
    }

    /// A message that is whole, shown and sent. False when it is of no kind
    /// that can be shown.
    pub(super) fn send_ready(&mut self, chat: String, message: wa::Message, with: With) -> bool {
        let Some(mut shown) = content(&message) else {
            return false;
        };
        let id = self.new_message_id();
        shown.id = id.clone();
        shown.chat = chat;
        shown.ts = now();
        // Its link's picture as it is here, without waiting for the server's.
        if let Some(full) = with.picture.as_deref().and_then(picture_bytes) {
            shown.thumb = full;
        }
        if let Some(path) = &with.copy_of {
            shown.media_path = path.clone();
        }
        self.begin_send(shown, Some(Arc::new(message)), with);
        self.send_going(&id);
        true
    }

    /// Sends one that waits; without a connection it goes on waiting.
    pub(super) fn send_going(&mut self, id: &str) {
        let client = self.sender();
        let Some(going) = self.outbox.going.get_mut(id) else {
            return;
        };
        let Some(client) = client else {
            going.at = At::Waiting;
            return;
        };
        going.at = At::Sending;
        let chat = going.shown.chat.clone();
        match (&going.wire, &going.with.file) {
            (Some(wire), _) => {
                let one = (chat, id.to_owned(), wire.clone(), going.with.clone());
                self.write_out(client, vec![one]);
            }
            (None, Some(file)) => {
                let file = file.clone();
                self.upload_and_send(client, id.to_owned(), file, true);
            }
            (None, None) => {}
        }
    }

    /// Off the loop, one after the other as they were written.
    fn write_out(
        &self,
        client: Arc<Client>,
        messages: Vec<(String, String, Arc<wa::Message>, With)>,
    ) {
        let inputs = self.inputs.clone();
        let folder = self.dir.join("media");
        tokio::spawn(async move {
            for (chat, id, wire, with) in messages {
                let sent = write_one(&client, &chat, &id, &wire, &with, &folder).await;
                let input = sent.unwrap_or_else(|error| Input::SendFailed {
                    chat,
                    id,
                    error: format!("Couldn't send the message: {error}"),
                    offline: !client.is_logged_in(),
                    file: None,
                });
                let _ = inputs.send(input);
            }
        });
    }

    /// The library wrote it to the connection. It is WhatsApp's once that
    /// answers (see [`Self::answered`]).
    pub(super) fn written(&mut self, mut message: Message, wire: Arc<wa::Message>) {
        // Its account was logged out meanwhile: nothing of it comes back.
        if self.me.is_none() {
            return;
        }
        let id = message.id.clone();
        // A receipt can arrive and settle the outbox entry before our task
        // reports the write; don't re-insert an already-archived message.
        if !self.outbox.holds(&id) && self.store.message(&message.chat, &id).is_some() {
            return;
        }
        let shown = if self.outbox.holds(&id) {
            message.status = 0;
            message.pending = true;
            self.settle_quote(&mut message);
            self.name_mentions(&mut message);
            self.keep_in_outbox(&message, &wire);
            Some(message)
        } else {
            // Not shown before: a poll, a voice message, one viewed once.
            self.begin_send(message, Some(wire.clone()), With::default());
            None
        };
        let Some(going) = self.outbox.going.get_mut(&id) else {
            return;
        };
        if let Some(mut message) = shown {
            // Written before: the copy of its file made then.
            if (going.tries > 0 || going.offline_tries > 0) && message.media_path.is_empty() {
                message.media_path = std::mem::take(&mut going.shown.media_path);
            }
            if let Some(full) = going.with.picture.as_deref().and_then(picture_bytes) {
                message.thumb = full;
            }
            going.shown = message;
        }
        going.wire = Some(wire);
        going.with.file = None;
        going.with.copy_of = None;
        going.tries += 1;
        going.at = At::Written(Instant::now());
        if let Some(error) = self.outbox.answer(&id) {
            self.answered(&id, error.as_deref());
        }
    }

    /// WhatsApp's answer to a message, or to a change to one: it has it, or
    /// won't take it (`error`, its code).
    pub(super) fn answered(&mut self, id: &str, error: Option<&str>) {
        let at = self.outbox.going.get(id).map(|going| going.at);
        match at {
            Some(At::Written(_) | At::Failed) => match error {
                None => self.taken(id),
                Some(code) => {
                    log::warn!("WhatsApp turned down message {id}: {code}");
                    self.not_sent(id);
                    self.error("WhatsApp didn't take the message");
                }
            },
            None if self.outbox.changes.contains_key(id) => {
                let Some((change, _)) = self.outbox.changes.remove(id) else {
                    return;
                };
                match error {
                    None => self.change_made(change),
                    Some(code) => {
                        log::warn!("WhatsApp turned down a change ({id}): {code}");
                        self.change_failed(&change);
                    }
                }
            }
            _ => self.outbox.keep_answer(id, error),
        }
    }

    /// Somebody has it, so WhatsApp does. One the library hasn't said is
    /// written yet waits for that: until then its bubble knows neither what
    /// its file is downloaded with nor where our copy of it is, and a large
    /// file is still being copied when the receipt is here.
    pub(super) fn received(&mut self, id: &str) {
        let Some(going) = self.outbox.going.get(id) else {
            return;
        };
        let whole = match going.at {
            At::Written(_) | At::Failed => true,
            At::Waiting => going.wire.is_some(),
            At::Sending => false,
        };
        if whole {
            self.taken(id);
        } else {
            // Once, whoever else in a group has it too.
            let _ = self.outbox.answer(id);
            self.outbox.keep_answer(id, None);
        }
    }

    /// WhatsApp has it: into the archive, with its tick.
    fn taken(&mut self, id: &str) {
        let Some(going) = self.outbox.going.remove(id) else {
            return;
        };
        let _ = self.store.outbox_remove(id);
        let mut message = going.shown;
        let chat = message.chat.clone();
        let raced = self
            .pending_receipts
            .remove(&(chat.clone(), id.to_owned()))
            .unwrap_or(0);
        message.status = raced.max(SENT);
        message.pending = false;
        message.failed = false;
        let status = message.status;
        let _ = self.file(message, false);
        self.emit.emit(&Event::Tick {
            chat: &chat,
            id,
            status,
        });
        self.reconcile_prearrived_receipts(&chat, id);
        self.chats_changed();
    }

    /// It couldn't be sent: its bubble stays and says so, and it can be sent
    /// again from there. A connection that went meanwhile isn't that: it goes
    /// with the next one.
    pub(super) fn send_failed(
        &mut self,
        chat: String,
        id: String,
        error: String,
        offline: bool,
        file: Option<Box<MediaRequest>>,
    ) {
        if self.me.is_none() {
            return;
        }
        // Kept in the log, so a send a friend reports failing says why:
        // which chat kind (not which chat) and the library's own words.
        log::warn!("{} {id}: {error}", send_target(&chat));
        if !self.outbox.holds(&id) {
            // A voice message, shown only now that it stays here.
            let context = file.as_deref().and_then(|file| self.media_context(file));
            let shown = file
                .as_deref()
                .and_then(|file| pending_media(file, context, &id));
            let Some(shown) = shown else {
                return self.error(&error);
            };
            let with = With {
                file,
                ..With::default()
            };
            self.begin_send(shown, None, with);
        }
        let Some(going) = self.outbox.going.get_mut(&id) else {
            return;
        };
        if offline {
            going.offline_tries = going.offline_tries.saturating_add(1);
            if going.offline_tries < TRIES * 2 {
                going.at = At::Waiting;
                if self.connected && self.sender().is_some() {
                    // There is another one already.
                    self.send_going(&id);
                }
                return;
            }
        } else {
            going.tries = going.tries.saturating_add(1);
        }
        self.not_sent(&id);
        self.error(&error);
    }

    fn not_sent(&mut self, id: &str) {
        let Some(going) = self.outbox.going.get_mut(id) else {
            return;
        };
        going.at = At::Failed;
        going.shown.failed = true;
        let chat = going.shown.chat.clone();
        let _ = self.store.outbox_failed(id, true);
        self.emit.emit(&Event::Going {
            chat: &chat,
            id,
            failed: true,
        });
    }

    /// "Send again", on one that couldn't be sent.
    pub(super) fn resend(&mut self, id: &str) {
        let Some(going) = self.outbox.going.get_mut(id) else {
            return;
        };
        if going.at != At::Failed {
            return;
        }
        going.tries = 0;
        going.offline_tries = 0;
        going.shown.failed = false;
        going.shown.ts = now();
        let (chat, ts) = (going.shown.chat.clone(), going.shown.ts);
        let _ = self.store.outbox_again(id, ts);
        self.emit.emit(&Event::Going {
            chat: &chat,
            id,
            failed: false,
        });
        self.send_going(id);
    }

    /// Deletes one that wasn't sent; false when it isn't one.
    pub(super) fn drop_going(&mut self, id: &str) -> bool {
        if !matches!(
            self.outbox.going.get(id).map(|going| going.at),
            Some(At::Waiting | At::Failed)
        ) {
            return false;
        }
        let Some(going) = self.outbox.going.remove(id) else {
            return false;
        };
        remove_temporary(&going);
        let _ = self.store.outbox_remove(id);
        self.emit.emit(&Event::Deleted {
            chat: &going.shown.chat,
            id,
        });
        true
    }

    /// Connected: what waited goes, and what was written to the last
    /// connection without an answer goes again, in the order it was written.
    pub(super) fn send_waiting(&mut self) {
        for change in std::mem::take(&mut self.outbox.changes).into_values() {
            self.change_failed(&change.0);
        }
        let waiting: Vec<String> = self.outbox_of(|at| matches!(at, At::Waiting | At::Written(_)));
        self.send_all(waiting);
    }

    /// Each minute: those WhatsApp didn't answer, and any still waiting.
    pub(super) fn check_going(&mut self) {
        if !self.connected || self.sender().is_none() {
            return;
        }
        let late: Vec<String> = self
            .outbox
            .changes
            .iter()
            .filter(|(_, (_, since))| since.elapsed() > ANSWER_WITHIN)
            .map(|(id, _)| id.clone())
            .collect();
        for id in late {
            if let Some((change, _)) = self.outbox.changes.remove(&id) {
                self.change_failed(&change);
            }
        }
        let waiting = self.outbox_of(|at| match at {
            At::Waiting => true,
            At::Written(since) => since.elapsed() > ANSWER_WITHIN,
            _ => false,
        });
        self.send_all(waiting);
    }

    fn outbox_of(&self, wanted: impl Fn(At) -> bool) -> Vec<String> {
        let mut ids: Vec<(u64, String)> = self
            .outbox
            .going
            .iter()
            .filter(|(_, going)| wanted(going.at))
            .map(|(id, going)| (going.order, id.clone()))
            .collect();
        ids.sort_unstable();
        ids.into_iter().map(|(_, id)| id).collect()
    }

    fn send_all(&mut self, ids: Vec<String>) {
        let Some(client) = self.sender() else {
            return;
        };
        let mut ready = Vec::new();
        for id in ids {
            let Some(going) = self.outbox.going.get_mut(&id) else {
                continue;
            };
            if going.tries >= TRIES || now() - going.shown.ts > STALE {
                self.not_sent(&id);
                continue;
            }
            let Some(wire) = going.wire.clone() else {
                self.send_going(&id);
                continue;
            };
            going.at = At::Sending;
            ready.push((going.shown.chat.clone(), id, wire, going.with.clone()));
        }
        if !ready.is_empty() {
            self.write_out(client, ready);
        }
    }

    /// A deletion or an edit was written, under an id of its own.
    pub(super) fn change_written(&mut self, id: String, change: Change) {
        if self.me.is_none() {
            return;
        }
        match self.outbox.answer(&id) {
            Some(error) => {
                self.outbox
                    .changes
                    .insert(id.clone(), (change, Instant::now()));
                self.answered(&id, error.as_deref());
            }
            None => {
                self.outbox.changes.insert(id, (change, Instant::now()));
            }
        }
    }

    fn change_made(&mut self, change: Change) {
        match change {
            Change::Delete { chat, id, ours } => {
                let by = if ours { Deleter::Us } else { Deleter::Admin };
                self.revoked(&chat, &id, by);
            }
            Change::Edit { chat, id, message } => self.edited(&chat, &id, &message, None),
        }
    }

    fn change_failed(&self, change: &Change) {
        self.error(match change {
            Change::Delete { .. } => "WhatsApp didn't delete the message",
            Change::Edit { .. } => "WhatsApp didn't take the edit",
        });
    }
}

fn picture_bytes(full: &str) -> Option<Vec<u8>> {
    use base64::Engine as _;
    base64::engine::general_purpose::STANDARD
        .decode(full)
        .ok()
        .filter(|bytes| !bytes.is_empty())
}

async fn write_one(
    client: &Arc<Client>,
    chat: &str,
    id: &str,
    wire: &wa::Message,
    with: &With,
    folder: &std::path::Path,
) -> Result<Input, String> {
    let to: Jid = chat.parse().map_err(|_| "no usable WhatsApp ID")?;
    let id = whatsapp_rust::MessageId::new(id.to_owned()).map_err(|error| error.to_string())?;
    let mut message = wire.clone();
    if let Some(full) = &with.picture {
        link_preview::upload_full(client, &mut message, full).await;
    }
    let request = whatsapp_rust::SendRequest::new(&to, message)
        .with_options(whatsapp_rust::SendOptions::default().with_message_id(id));
    let sent = client
        .send(request)
        .await
        .map_err(|error| error.to_string())?;
    let mut input = sent_input(chat.to_owned(), &sent);
    if let (Input::Sent(message, _), Some(source)) = (&mut input, &with.copy_of) {
        compose::keep_copy(message, folder, None, Some(source));
    }
    Ok(input)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::Mutex;

    const CHAT: &str = "905551112233@s.whatsapp.net";

    fn engine() -> (Engine, Arc<Mutex<Vec<serde_json::Value>>>) {
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let said = Arc::new(Mutex::new(Vec::new()));
        let heard = said.clone();
        let emit = Emitter::new(move |event| {
            heard
                .lock()
                .unwrap()
                .push(serde_json::from_str(event).unwrap());
        });
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        engine.me = Some("905550000001@s.whatsapp.net".to_owned());
        (engine, said)
    }

    /// As the library says it once a message is written to the connection.
    fn write(engine: &mut Engine, id: &str) {
        let going = &engine.outbox.going[id];
        let mut message = going.shown.clone();
        message.pending = false;
        message.status = SENT;
        let wire = going.wire.clone().unwrap();
        engine.written(message, wire);
    }

    fn say(engine: &mut Engine, text: &str) -> String {
        engine.send_text(CHAT.into(), text.into(), None, None, Vec::new(), None);
        engine
            .outbox
            .of_chat(CHAT)
            .last()
            .map(|message| message.id.clone())
            .unwrap()
    }

    #[test]
    fn a_message_is_sent_when_whatsapp_says_it_has_it() {
        let (mut engine, said) = engine();
        // No connection: it shows, with the clock, and waits.
        let id = say(&mut engine, "hello");
        let shown = engine.outbox.of_chat(CHAT);
        assert_eq!(shown.len(), 1);
        assert!(shown[0].pending && !shown[0].failed);
        assert!(engine.store.message(CHAT, &id).is_none());
        assert_eq!(engine.store.outbox().unwrap().len(), 1);
        // Written to the connection isn't sent.
        write(&mut engine, &id);
        assert!(engine.store.message(CHAT, &id).is_none());
        // The answer to something else changes nothing.
        engine.answered("ANOTHER", None);
        assert!(engine.outbox.holds(&id));
        engine.answered(&id, None);
        let message = engine.store.message(CHAT, &id).unwrap();
        assert_eq!((message.text.as_str(), message.status), ("hello", SENT));
        assert!(!engine.outbox.holds(&id));
        assert!(engine.store.outbox().unwrap().is_empty());
        let last = said.lock().unwrap();
        let tick = last.iter().find(|event| event["type"] == "tick").unwrap();
        assert_eq!(
            (tick["id"].as_str().unwrap(), tick["status"].as_u64()),
            (id.as_str(), Some(1))
        );
    }

    #[tokio::test]
    async fn an_answer_or_a_receipt_may_come_first() {
        let (mut engine, _) = engine();
        let id = say(&mut engine, "hello");
        engine.outbox.going.get_mut(&id).unwrap().at = At::Sending;
        engine.answered(&id, None);
        assert!(engine.store.message(CHAT, &id).is_none());
        write(&mut engine, &id);
        assert!(engine.store.message(CHAT, &id).is_some());
        // Somebody read it: no answer is needed.
        let id = say(&mut engine, "again");
        write(&mut engine, &id);
        engine
            .pending_receipts
            .insert((CHAT.to_owned(), id.clone()), READ);
        engine.received(&id);
        assert_eq!(engine.store.message(CHAT, &id).unwrap().status, READ);
    }

    #[tokio::test]
    async fn one_turned_down_stays_and_can_be_sent_again() {
        let (mut engine, said) = engine();
        let id = say(&mut engine, "hello");
        write(&mut engine, &id);
        engine.answered(&id, Some("463"));
        assert!(engine.outbox.of_chat(CHAT)[0].failed);
        assert!(engine.store.message(CHAT, &id).is_none());
        assert!(
            said.lock()
                .unwrap()
                .iter()
                .any(|event| event["type"] == "going" && event["failed"] == true)
        );
        engine.resend(&id);
        assert!(!engine.outbox.of_chat(CHAT)[0].failed);
        write(&mut engine, &id);
        engine.answered(&id, None);
        assert!(engine.store.message(CHAT, &id).is_some());
        // Or deleted, which is only here.
        let id = say(&mut engine, "never mind");
        engine.delete_message(CHAT.into(), id.clone(), false);
        assert!(!engine.outbox.holds(&id));
        assert!(engine.store.outbox().unwrap().is_empty());
    }

    #[test]
    fn a_send_without_a_connection_is_not_a_failure() {
        let (mut engine, _) = engine();
        let id = say(&mut engine, "hello");
        engine.send_failed(CHAT.into(), id.clone(), "no connection".into(), true, None);
        assert!(!engine.outbox.of_chat(CHAT)[0].failed);
        engine.send_failed(
            CHAT.into(),
            id.clone(),
            "no such number".into(),
            false,
            None,
        );
        assert!(engine.outbox.of_chat(CHAT)[0].failed);
    }

    #[test]
    fn what_waits_is_there_after_a_restart_in_its_order() {
        let (mut engine, _) = engine();
        let first = say(&mut engine, "one");
        let second = say(&mut engine, "two");
        engine.not_sent(&first);
        engine.outbox.clear();
        engine.restore_outbox();
        let waiting = engine.outbox.of_chat(CHAT);
        assert_eq!(
            waiting
                .iter()
                .map(|message| (message.id.as_str(), message.text.as_str(), message.failed))
                .collect::<Vec<_>>(),
            [
                (first.as_str(), "one", true),
                (second.as_str(), "two", false)
            ]
        );
        // Logged out: none of it goes to the next account's chats.
        engine.me = None;
        write(&mut engine, &second);
        engine.answered(&second, None);
        assert!(engine.store.message(CHAT, &second).is_none());
    }

    #[test]
    fn a_deletion_is_made_here_once_whatsapp_has_it() {
        let (mut engine, _) = engine();
        for id in ["A", "B"] {
            engine
                .store
                .add_message(&Message {
                    id: id.into(),
                    chat: CHAT.into(),
                    from_me: true,
                    ts: 10,
                    text: "hello".into(),
                    status: SENT,
                    ..Message::default()
                })
                .unwrap();
        }
        let delete = |id: &str| Change::Delete {
            chat: CHAT.into(),
            id: id.into(),
            ours: true,
        };
        engine.change_written("DELETES-A".into(), delete("A"));
        assert_eq!(engine.store.message(CHAT, "A").unwrap().text, "hello");
        engine.answered("DELETES-A", None);
        assert_eq!(engine.store.message(CHAT, "A").unwrap().kind, "revoked");
        // Turned down, the message is as it was.
        engine.answered("DELETES-B", Some("400"));
        engine.change_written("DELETES-B".into(), delete("B"));
        assert_eq!(engine.store.message(CHAT, "B").unwrap().text, "hello");
        assert!(engine.outbox.changes.is_empty());
    }

    #[test]
    fn a_poll_and_an_event_disappear_with_the_rest() {
        let (mut engine, _) = engine();
        engine.store.touch_chat(CHAT, None, 10, 0).unwrap();
        engine.store.set_ephemeral(CHAT, 86_400).unwrap();
        for multiple in [false, true] {
            let options = vec!["Yes".to_owned(), "No".to_owned()];
            engine.send_poll(CHAT.into(), "Lunch?".into(), options, multiple);
        }
        let event = serde_json::json!({"chat": CHAT, "name": "Lunch", "start": 1_900_000_000});
        engine.send_event(serde_json::from_value(event).unwrap());
        let mut going: Vec<&Going> = engine.outbox.going.values().collect();
        going.sort_by_key(|going| going.order);
        let wires: Vec<&wa::Message> = going
            .iter()
            .map(|going| going.wire.as_deref().unwrap())
            .collect();
        let one = wires[0].poll_creation_message_v3.as_option().unwrap();
        let many = wires[1].poll_creation_message.as_option().unwrap();
        let event = wires[2].event_message.as_option().unwrap();
        assert_eq!(one.selectable_options_count, Some(1));
        assert_eq!(many.selectable_options_count, Some(0));
        for context in [&one.context_info, &many.context_info, &event.context_info] {
            assert_eq!(context.as_option().unwrap().expiration, Some(86_400));
        }
        for wire in &wires {
            let context = wire.message_context_info.as_option().unwrap();
            assert_eq!(context.message_secret.as_ref().map(Vec::len), Some(32));
        }
    }

    #[tokio::test]
    async fn files_go_in_the_order_they_were_given() {
        let mut turns = Turns::default();
        let (mut video, mut photo, mut elsewhere) =
            (turns.take(CHAT), turns.take(CHAT), turns.take("other"));
        video.come().await;
        elsewhere.come().await;
        // The photo is up already, and waits for the video, sent or not.
        let photo = tokio::spawn(async move { photo.come().await });
        tokio::time::sleep(Duration::from_millis(20)).await;
        assert!(!photo.is_finished());
        drop(video);
        photo.await.unwrap();
    }

    #[test]
    fn an_unsent_one_stands_by_its_time() {
        let at = |id: &str, ts: i64| Message {
            id: id.into(),
            ts,
            ..Message::default()
        };
        let mut messages = vec![at("a", 1), at("b", 5), at("c", 9)];
        among(&mut messages, vec![at("b", 5), at("d", 5), at("e", 20)]);
        let ids: Vec<&str> = messages.iter().map(|message| message.id.as_str()).collect();
        assert_eq!(ids, ["a", "b", "d", "c", "e"]);
    }

    #[test]
    fn offline_retries_do_not_exhaust_online_send_cap_and_a_late_write_does_not_duplicate() {
        let (mut engine, _) = engine();
        let id = say(&mut engine, "offline msg");
        // Three offline send failures must leave `tries == 0` so reconnect can still send it.
        for _ in 0..TRIES {
            engine.send_failed(CHAT.into(), id.clone(), "offline".into(), true, None);
        }
        let going = &engine.outbox.going[&id];
        assert_eq!(going.tries, 0);
        assert_eq!(going.offline_tries, TRIES);
        assert!(going.at == At::Waiting);

        // Written after all, before the connection went: a receipt settles it, and a late
        // `written()` for the same message must not resurrect a pending duplicate.
        let mut msg = going.shown.clone();
        let wire = going.wire.clone().unwrap();
        engine.received(&id);
        assert!(!engine.outbox.holds(&id));
        assert!(engine.store.message(CHAT, &id).is_some());
        msg.status = SENT;
        engine.written(msg, wire);
        assert!(!engine.outbox.holds(&id));
    }

    #[test]
    fn a_receipt_ahead_of_a_sent_file_leaves_it_what_it_is_downloaded_with() {
        use whatsapp_rust::waproto::protobuf::{Message as _, MessageField};
        let (mut engine, _) = engine();
        let photo = |sent: bool| {
            let mut image = wa::message::ImageMessage::default();
            image.mimetype = Some("image/jpeg".into());
            if sent {
                image.direct_path = Some("/v/x".into());
                image.media_key = Some(vec![7; 32]);
            }
            let mut wire = wa::Message::default();
            wire.image_message = MessageField::some(image);
            wire
        };
        let shown = |sent: bool, path: &str| {
            let mut shown = content::content(&photo(sent)).unwrap();
            shown.id = "PHOTO".into();
            shown.chat = CHAT.into();
            shown.from_me = true;
            shown.ts = now();
            shown.media_path = path.into();
            shown
        };
        engine.begin_send(shown(false, "original.jpg"), None, With::default());
        engine.outbox.going.get_mut("PHOTO").unwrap().at = At::Sending;
        // Both of them have it while our copy is still being made.
        engine.received("PHOTO");
        engine.received("PHOTO");
        assert!(engine.outbox.holds("PHOTO"));
        assert!(engine.store.message(CHAT, "PHOTO").is_none());
        assert_eq!(engine.outbox.answers.len(), 1);

        engine.written(shown(true, "copy.jpg"), Arc::new(photo(true)));
        assert!(!engine.outbox.holds("PHOTO"));
        assert!(engine.outbox.answers.is_empty());
        let (_, media, path) = engine.store.media(CHAT, "PHOTO").unwrap().unwrap();
        let image = wa::message::ImageMessage::decode_from_slice(&media).unwrap();
        assert_eq!(image.media_key.as_deref(), Some(&[7u8; 32][..]));
        assert_eq!(image.direct_path.as_deref(), Some("/v/x"));
        assert_eq!(path, "copy.jpg");
        assert_eq!(engine.store.message(CHAT, "PHOTO").unwrap().status, SENT);
    }

    #[test]
    fn rename_chat_logout_guard_and_temporary_cleanup_work() {
        let (mut engine, _) = engine();
        let lid = "123456@lid";
        let pn = "905551112233@s.whatsapp.net";
        let temp = std::env::temp_dir().join(format!("winzap-outbox-tmp-{}", std::process::id()));
        std::fs::write(&temp, b"voice").unwrap();
        let temp_path = temp.to_string_lossy().into_owned();

        let shown = Message {
            id: "M-TMP".into(),
            chat: lid.into(),
            ts: 100,
            kind: "audio".into(),
            ..Message::default()
        };
        let req = MediaRequest {
            chat: lid.into(),
            kind: "audio".into(),
            path: temp_path,
            caption: String::new(),
            mimetype: String::new(),
            file_name: String::new(),
            width: 0,
            height: 0,
            thumb: String::new(),
            reply_to: None,
            duration: 1,
            ptt: true,
            gif: false,
            waveform: String::new(),
            view_once: false,
            mentions: Vec::new(),
            temporary: true,
        };
        engine.begin_send(
            shown,
            None,
            With {
                file: Some(Box::new(req)),
                ..With::default()
            },
        );
        engine.change_written(
            "DEL-1".into(),
            Change::Delete {
                chat: lid.into(),
                id: "OLD".into(),
                ours: true,
            },
        );

        engine.outbox.rename_chat(lid, pn);
        assert!(engine.outbox.of_chat(lid).is_empty());
        assert_eq!(engine.outbox.of_chat(pn).len(), 1);
        assert_eq!(
            engine.outbox.going["M-TMP"]
                .with
                .file
                .as_ref()
                .unwrap()
                .chat,
            pn
        );
        match &engine.outbox.changes["DEL-1"].0 {
            Change::Delete { chat, .. } => assert_eq!(chat, pn),
            _ => panic!("expected delete change"),
        }

        // Dropping an unsent temporary media item deletes its temp file.
        assert!(engine.drop_going("M-TMP"));
        assert!(!temp.exists());

        // Logged out: change_written is ignored.
        engine.me = None;
        engine.change_written(
            "DEL-2".into(),
            Change::Delete {
                chat: pn.into(),
                id: "OLD2".into(),
                ours: true,
            },
        );
        assert!(!engine.outbox.changes.contains_key("DEL-2"));
    }
}
