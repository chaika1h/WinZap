//! The history is safe before the phone is told it arrived.
//!
//! The phone sends the history once, when WinZap is linked, in parts that
//! come faster than they can be stored. Left to itself, the library tells it
//! of each as soon as it hears of it, before even fetching it: closing WinZap
//! in the middle, or a crash, lost every part still waiting, for good. With
//! this hook each part is noted in the archive first, then kept there itself
//! once it is fetched, and let go of when its messages are stored. What is
//! left at the next connection is taken up from there, one at a time.

use super::*;
use whatsapp_rust::{HistorySyncDurabilityHook, HistorySyncError, HistorySyncKey};
use whatsapp_rust::{HistorySyncMetadata, HookResult};

/// How long the library waits for a part to be kept.
const KEEP_WAIT: Duration = Duration::from_secs(60);

/// A part that is here but could not be stored this many times (it can't be
/// read, or WinZap stops at it) is given up, or it would be so at every start.
const PART_TRIES: u32 = 5;

/// A part still to be fetched is given up after this long: WhatsApp doesn't
/// keep it for ever.
const PART_DAYS: i64 = 30;

/// Which part a payload is of: the library hands its events over without.
pub(super) type Digest = [u8; 32];

pub(super) fn digest(payload: &[u8]) -> Digest {
    use sha2::Digest as _;
    sha2::Sha256::digest(payload).into()
}

pub(super) type Kept = tokio::sync::oneshot::Sender<Result<(), String>>;

/// The parts the archive keeps that this connection knows of.
#[derive(Default)]
pub(super) struct Parts {
    /// Under way, or tried: not taken up again before the next connection.
    seen: HashSet<i64>,
    /// Those here, waiting to be stored.
    here: HashMap<Digest, i64>,
    /// Those left by an earlier connection.
    again: HashSet<i64>,
    /// The one being taken up.
    taking: Option<i64>,
}

impl Parts {
    pub(super) fn taking(&self) -> bool {
        self.taking.is_some()
    }

    fn is_here(&self, part: i64) -> bool {
        self.here.values().any(|here| *here == part)
    }

    /// Whether what came in `payload` was left by an earlier connection.
    pub(super) fn is_again(&self, payload: &Digest) -> bool {
        self.here
            .get(payload)
            .is_some_and(|part| self.again.contains(part))
    }
}

/// What became of a part once its turn came.
#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum PartEnd {
    Stored,
    /// The disk could not take it (it is full): not the part's fault.
    NoRoom,
    /// Not read, or not all of it stored.
    Failed,
}

impl PartEnd {
    pub(super) fn of(error: &anyhow::Error) -> Self {
        if crate::store::no_room(error) {
            Self::NoRoom
        } else {
            Self::Failed
        }
    }
}

pub(super) struct KeepHistory(pub(super) mpsc::UnboundedSender<Input>);

impl KeepHistory {
    async fn ask(&self, input: impl FnOnce(Kept) -> Input) -> HookResult {
        let (kept, wait) = tokio::sync::oneshot::channel();
        self.0
            .send(input(kept))
            .map_err(|_| "the engine has stopped")?;
        match tokio::time::timeout(KEEP_WAIT, wait).await {
            Ok(Ok(Ok(()))) => Ok(()),
            Ok(Ok(Err(error))) => {
                log::warn!("a part of the history is not kept: {error}");
                Err(error.into())
            }
            Ok(Err(_)) => Err("the engine stopped before keeping it".into()),
            Err(_) => Err("not kept in time".into()),
        }
    }
}

/// Older messages asked for from an open chat are asked for again by
/// scrolling there: an answer from days ago is of no use.
fn asked_for(metadata: &HistorySyncMetadata<'_>) -> bool {
    metadata.sync_type == Some(wa::message::HistorySyncType::ON_DEMAND as i32)
}

#[async_trait::async_trait]
impl HistorySyncDurabilityHook for KeepHistory {
    async fn on_notification(
        &self,
        key: &HistorySyncKey,
        metadata: &HistorySyncMetadata<'_>,
        notification: &[u8],
    ) -> HookResult {
        if asked_for(metadata) {
            return Ok(());
        }
        let (key, note) = (key.clone(), notification.to_vec());
        self.ask(|kept| Input::NotePart { key, note, kept }).await
    }

    async fn on_compressed_chunk(
        &self,
        key: &HistorySyncKey,
        metadata: &HistorySyncMetadata<'_>,
        compressed: &[u8],
    ) -> HookResult {
        if asked_for(metadata) {
            return Ok(());
        }
        let (key, payload) = (key.clone(), compressed.to_vec());
        let digest = digest(&payload);
        self.ask(|kept| Input::KeepPart {
            key,
            payload,
            digest,
            kept,
        })
        .await
    }
}

/// A part's note with the part itself in it, as WhatsApp sends the small
/// ones: the library then has nothing to fetch.
fn with_payload(mut note: Vec<u8>, payload: Option<Vec<u8>>) -> Vec<u8> {
    if payload.is_some() {
        let mut inside = wa::message::HistorySyncNotification::default();
        inside.initial_hist_bootstrap_inline_payload = payload;
        // One after the other, two of a kind are read as one.
        note.extend(whatsapp_rust::waproto::codec::history_sync_notification_to_vec(&inside));
    }
    note
}

impl Engine {
    /// A part was announced: noted before the server hears that it was.
    pub(super) fn note_part(&mut self, key: &HistorySyncKey, note: &[u8], kept: Kept) {
        if self.client.is_none() {
            let _ = kept.send(Err("logged out".to_owned()));
            return;
        }
        let noted = self
            .store
            .note_history_part(&key.chat, &key.sender, &key.id, note, now())
            .map(|part| {
                self.history_parts.seen.insert(part);
            });
        let _ = kept.send(noted.map_err(|error| error.to_string()));
    }

    /// A part is here: kept before the phone hears that it is.
    pub(super) fn keep_part(
        &mut self,
        key: &HistorySyncKey,
        payload: &[u8],
        digest: Digest,
        kept: Kept,
    ) {
        let filled = self
            .store
            .fill_history_part(&key.chat, &key.sender, &key.id, payload)
            .map(|part| {
                // None: logged out meanwhile.
                if let Some(part) = part {
                    self.history_parts.here.insert(digest, part);
                }
            });
        let _ = kept.send(filled.map_err(|error| error.to_string()));
    }

    /// A payload had its turn: its part, if it is one, is let go of when it
    /// was stored.
    pub(super) fn part_ended(&mut self, payload: &Digest, end: PartEnd) {
        let Some(part) = self.history_parts.here.remove(payload) else {
            return;
        };
        let done = match end {
            PartEnd::Stored => self.store.drop_history_part(part),
            PartEnd::NoRoom => self.store.set_history_part_tries(part, 0),
            PartEnd::Failed => Ok(()),
        };
        if let Err(error) = done {
            log::warn!("a kept part of the history not updated: {error}");
        }
        if end == PartEnd::Stored {
            self.history_parts.seen.remove(&part);
            self.history_parts.again.remove(&part);
        }
        if self.history_parts.taking == Some(part) {
            self.history_parts.taking = None;
            self.take_up_history();
        }
    }

    /// Connected: the parts an earlier connection left are taken up, those
    /// this one could not fetch too.
    pub(super) fn take_up_history_left(&mut self) {
        let here: HashSet<i64> = self.history_parts.here.values().copied().collect();
        self.history_parts.seen.retain(|part| here.contains(part));
        self.history_parts.taking = self.history_parts.taking.filter(|part| here.contains(part));
        let left = self.store.history_parts().unwrap_or(0);
        if left > 0 {
            log::info!("history: {left} part(s) from the phone still to be stored");
        }
        self.take_up_history();
    }

    /// The next part left, one at a time: each is some megabytes, and a lot
    /// more once it is read.
    fn take_up_history(&mut self) {
        if self.history_parts.taking() || !self.connected {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        loop {
            let left = match self.store.next_history_part(&self.history_parts.seen) {
                Ok(Some(left)) => left,
                Ok(None) => return,
                Err(error) => {
                    log::warn!("the parts of the history left are not read: {error}");
                    return;
                }
            };
            let hopeless = match left.payload {
                Some(_) => left.tries >= PART_TRIES,
                None => now() - left.noted > PART_DAYS * 86_400,
            };
            // Counted before it is tried: WinZap may stop at it.
            let counted = if hopeless {
                log::warn!("a part of the history from the phone is lost: it can't be had or read");
                self.store.drop_history_part(left.part)
            } else {
                self.store
                    .set_history_part_tries(left.part, left.tries.saturating_add(1))
            };
            if let Err(error) = counted {
                log::warn!("a kept part of the history not updated: {error}");
                return;
            }
            if hopeless {
                continue;
            }
            let part = left.part;
            self.history_parts.seen.insert(part);
            self.history_parts.again.insert(part);
            self.history_parts.taking = Some(part);
            let inputs = self.urgent.clone();
            tokio::spawn(async move {
                let key = HistorySyncKey::new(left.chat, left.sender, left.id);
                let note = with_payload(left.note, left.payload);
                let taken = client.replay_history_sync_notification(&key, &note).await;
                let _ = inputs.send(Input::PartTaken { part, taken });
            });
            return;
        }
    }

    /// The library has been through a part left over. Its history, if it had
    /// any, came before this and waits to be stored.
    pub(super) fn part_taken(&mut self, part: i64, taken: Result<(), HistorySyncError>) {
        if let Err(error) = &taken {
            log::warn!("a part of the history left for the next connection: {error}");
            if matches!(error, HistorySyncError::NotificationAccountMismatch) {
                // Another account's, linked here before.
                let _ = self.store.drop_history_part(part);
            }
        }
        if self.history_parts.taking != Some(part)
            || (taken.is_ok() && self.history_parts.is_here(part))
        {
            return;
        }
        self.history_parts.taking = None;
        self.take_up_history();
        self.maybe_finish_history();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use wa::history_sync::HistorySyncType as Sync;
    use whatsapp_rust::wacore::store::traits::DeviceStore as _;

    const ME: &str = "905550000001@s.whatsapp.net";
    const FRIEND: &str = "905551112233@s.whatsapp.net";
    const OTHER: &str = "905551112244@s.whatsapp.net";

    /// An engine over the archive in `dir`, as WinZap starts it, with what
    /// the library and the decoder hand it. It connects to nothing.
    struct Started {
        engine: Engine,
        urgent: mpsc::UnboundedReceiver<Input>,
        decoded: mpsc::UnboundedReceiver<DecodedHistory>,
        hook: KeepHistory,
        /// The percentages the app was told.
        shown: Arc<std::sync::Mutex<Vec<u64>>>,
    }

    impl Started {
        async fn new(dir: &std::path::Path) -> Self {
            let key = crate::vault::DbKey::for_tests(21);
            let session = crate::vault::open_session(&dir.join("session.db"), &key)
                .await
                .unwrap();
            let mut device = whatsapp_rust::wacore::store::Device::new();
            device.pn = Some(ME.parse().unwrap());
            session.save(&device).await.unwrap();
            drop(session);
            let store = Store::open_encrypted(&dir.join("archive.db"), &key).unwrap();
            let (inputs, _) = mpsc::unbounded_channel();
            let (urgent, urgent_rx) = mpsc::unbounded_channel();
            let shown = Arc::new(std::sync::Mutex::new(Vec::new()));
            let told = shown.clone();
            let emit = Emitter::new(move |json| {
                let event: serde_json::Value = serde_json::from_str(json).unwrap();
                if event["type"] == "sync_progress" {
                    told.lock()
                        .unwrap()
                        .push(event["percent"].as_u64().unwrap());
                }
            });
            let mut engine = Engine::new(dir.to_owned(), key, store, emit, inputs, urgent.clone());
            let Ok(bot) = engine.build_bot(true).await else {
                panic!("no client");
            };
            let client = bot.client();
            // A bot that runs does this itself; it would also connect.
            let turn = engine.bot_gen.load(std::sync::atomic::Ordering::Acquire);
            client
                .subscribe_handler(Arc::new(Forward {
                    tx: urgent.clone(),
                    turn,
                    current: engine.bot_gen.clone(),
                }))
                .detach();
            engine.client = Some(client);
            engine.connected = true;
            Self {
                decoded: engine.history_decoded_rx.take().unwrap(),
                engine,
                urgent: urgent_rx,
                hook: KeepHistory(urgent),
                shown,
            }
        }

        /// The loop's part in it, until nothing has come for a while.
        /// `store` as it goes; or only kept, as if WinZap closed first.
        async fn run(&mut self, store: bool) {
            loop {
                tokio::select! {
                    biased;
                    Some(input) = self.urgent.recv() => match input {
                        Input::NotePart { key, note, kept } => {
                            self.engine.note_part(&key, &note, kept);
                        }
                        Input::KeepPart { key, payload, digest, kept } => {
                            self.engine.keep_part(&key, &payload, digest, kept);
                        }
                        Input::PartTaken { part, taken } => self.engine.part_taken(part, taken),
                        Input::WhatsApp(_, event) => {
                            if store && let wa_events::Event::HistorySync(lazy) = &*event {
                                self.engine.enqueue_history((**lazy).clone());
                            }
                        }
                        _ => {}
                    },
                    Some(decoded) = self.decoded.recv() => self.engine.on_history_decoded(decoded),
                    _ = std::future::ready(()), if !self.engine.history_slices.is_empty() => {
                        self.engine.process_next_history_slice();
                    }
                    _ = tokio::time::sleep(Duration::from_millis(400)) => return,
                }
            }
        }

        fn texts(&self, chat: &str) -> Vec<String> {
            let mut texts: Vec<String> = self
                .engine
                .store
                .messages(chat, 100)
                .unwrap()
                .into_iter()
                .map(|message| message.text)
                .collect();
            texts.sort();
            texts
        }

        /// The library hears of a part from the phone, and hands it over.
        async fn arrives(&mut self, id: &str, history: Option<&wa::HistorySync>, store: bool) {
            let client = self.engine.client.clone().unwrap();
            let key = HistorySyncKey::new(ME, ME, id);
            let mut note = wa::message::HistorySyncNotification::default();
            note.sync_type = Some(wa::message::HistorySyncType::FULL);
            note.initial_hist_bootstrap_inline_payload = history.map(packed);
            let note = whatsapp_rust::waproto::codec::history_sync_notification_to_vec(&note);
            let arriving = tokio::spawn(async move {
                let _ = client.replay_history_sync_notification(&key, &note).await;
            });
            self.run(store).await;
            arriving.await.unwrap();
        }
    }

    fn folder(name: &str) -> std::path::PathBuf {
        let dir = std::env::temp_dir().join(format!("winzap-{name}-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        dir
    }

    /// As the phone packs it (zlib), only not made smaller.
    fn packed(history: &wa::HistorySync) -> Vec<u8> {
        let raw = history.encode_to_vec();
        let mut zlib = vec![0x78, 0x01];
        let blocks = raw.chunks(60_000).count();
        for (index, block) in raw.chunks(60_000).enumerate() {
            let length = u16::try_from(block.len()).unwrap();
            zlib.push(u8::from(index + 1 == blocks));
            zlib.extend(length.to_le_bytes());
            zlib.extend((!length).to_le_bytes());
            zlib.extend(block);
        }
        let (a, b) = raw.iter().fold((1u32, 0u32), |(a, b), byte| {
            let a = (a + u32::from(*byte)) % 65_521;
            (a, (b + a) % 65_521)
        });
        zlib.extend((b << 16 | a).to_be_bytes());
        zlib
    }

    /// A part of the history with a chat's message in it.
    fn part(chat: &str, text: &str, unread: u32) -> wa::HistorySync {
        let mut message = wa::Message::default();
        message.conversation = Some(text.to_owned());
        let mut key = wa::MessageKey::default();
        key.remote_jid = Some(chat.to_owned());
        key.from_me = Some(false);
        key.id = Some(format!("ID{}", text.replace(' ', "")));
        let mut web = wa::WebMessageInfo::default();
        web.key = whatsapp_rust::waproto::protobuf::MessageField::some(key);
        web.message = whatsapp_rust::waproto::protobuf::MessageField::some(message);
        web.message_timestamp = Some(1_700_000_000);
        let mut entry = wa::HistorySyncMsg::default();
        entry.message = whatsapp_rust::waproto::protobuf::MessageField::some(web);
        let mut conversation = wa::Conversation::default();
        conversation.id = chat.to_owned();
        conversation.unread_count = Some(unread);
        conversation.messages.push(entry);
        let mut history = wa::HistorySync::default();
        history.sync_type = Sync::FULL;
        history.progress = Some(55);
        history.conversations.push(conversation);
        history
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn what_was_not_stored_is_taken_up_at_the_next_start() {
        let dir = folder("history-left-test");
        {
            let mut before = Started::new(&dir).await;
            before
                .arrives("P1", Some(&part(FRIEND, "stored", 0)), true)
                .await;
            assert_eq!(before.texts(FRIEND), ["stored"]);
            assert_eq!(before.engine.store.history_parts().unwrap(), 0);
            // Two more are here when WinZap closes, and one only announced.
            for (id, chat, text) in [("P2", FRIEND, "waiting"), ("P3", OTHER, "waiting too")] {
                before.arrives(id, Some(&part(chat, text, 7)), false).await;
            }
            before.arrives("P4", None, false).await;
            assert_eq!(before.texts(FRIEND), ["stored"]);
            assert_eq!(before.engine.store.history_parts().unwrap(), 3);
        }
        let mut after = Started::new(&dir).await;
        after.engine.take_up_history_left();
        assert!(after.engine.history_busy());
        after.run(true).await;
        assert_eq!(after.texts(FRIEND), ["stored", "waiting"]);
        assert_eq!(after.texts(OTHER), ["waiting too"]);
        // The bar goes on from where it was (35 for the recent history, and
        // 55 in a hundred of the rest).
        assert_eq!(after.shown.lock().unwrap().first(), Some(&70));
        // A chat that was here has been read since; a new one is as it came.
        let unread = |chat: &str| {
            let chats = after.engine.store.chats().unwrap();
            chats.iter().find(|row| row.id == chat).unwrap().unread
        };
        assert_eq!((unread(FRIEND), unread(OTHER)), (0, 7));
        // The one to be fetched stays, for a connection that can.
        assert!(!after.engine.history_busy());
        let left = after
            .engine
            .store
            .next_history_part(&HashSet::new())
            .unwrap()
            .unwrap();
        assert_eq!((left.id.as_str(), left.tries), ("P4", 1));
        assert!(left.payload.is_none());
        assert_eq!(after.engine.store.history_parts().unwrap(), 1);
        drop(after);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn a_part_that_never_works_is_given_up() {
        let dir = folder("history-hopeless-test");
        let mut started = Started::new(&dir).await;
        started
            .arrives("BAD", Some(&part(FRIEND, "waiting", 0)), false)
            .await;
        // It can't be stored: found again at each connection, for a while.
        for tried in 1..=PART_TRIES {
            started.engine.history_parts = Parts::default();
            started.engine.take_up_history_left();
            started.run(false).await;
            let left = started
                .engine
                .store
                .next_history_part(&HashSet::new())
                .unwrap()
                .unwrap();
            assert_eq!(left.tries, tried);
        }
        started.engine.history_parts = Parts::default();
        started.engine.take_up_history_left();
        started.run(false).await;
        assert_eq!(started.engine.store.history_parts().unwrap(), 0);
        assert!(!started.engine.history_busy());
        drop(started);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn a_full_disk_does_not_lose_a_part() {
        let dir = folder("history-full-test");
        let mut started = Started::new(&dir).await;
        started.engine.store.let_disk_be_full(true);
        // Kept nowhere, so the phone is not told it is here.
        let key = HistorySyncKey::new(ME, ME, "NONE");
        let hook = KeepHistory(started.hook.0.clone());
        let noting = tokio::spawn(async move {
            let note = vec![0; 200_000];
            hook.on_notification(&key, &HistorySyncMetadata::default(), &note)
                .await
                .is_ok()
        });
        started.run(false).await;
        assert!(!noting.await.unwrap());
        started.engine.store.let_disk_be_full(false);

        let long = "word ".repeat(60_000);
        started
            .arrives("P1", Some(&part(FRIEND, &long, 0)), false)
            .await;
        started.engine.history_parts = Parts::default();
        started.engine.store.let_disk_be_full(true);
        started.engine.take_up_history_left();
        started.run(true).await;
        assert_eq!(started.engine.store.history_parts().unwrap(), 1);
        started.engine.store.let_disk_be_full(false);
        started.engine.take_up_history_left();
        started.run(true).await;
        assert_eq!(started.engine.store.history_parts().unwrap(), 0);
        assert_eq!(started.texts(FRIEND).len(), 1);
        drop(started);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn a_logout_lets_go_of_the_parts() {
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        store.note_history_part(ME, ME, "P1", b"note", 5).unwrap();
        let part = store.fill_history_part(ME, ME, "P1", b"itself").unwrap();
        // Noted again, it stays as it is.
        assert_eq!(
            Some(store.note_history_part(ME, ME, "P1", b"other", 9).unwrap()),
            part
        );
        let kept = store.next_history_part(&HashSet::new()).unwrap().unwrap();
        assert_eq!((kept.note, kept.noted), (b"note".to_vec(), 5));
        assert_eq!(kept.payload.as_deref(), Some(b"itself".as_slice()));
        store.clear().unwrap();
        assert_eq!(store.history_parts().unwrap(), 0);
        assert_eq!(
            store.fill_history_part(ME, ME, "P1", b"late").unwrap(),
            None
        );
    }
}
