//! The profile and settings page: our name, about and picture, who sees
//! what of us, and the people we blocked.

use super::*;

/// Folders by the path they really have (those that are there).
fn canonical(folders: &[std::path::PathBuf]) -> Vec<std::path::PathBuf> {
    folders
        .iter()
        .filter_map(|folder| std::fs::canonicalize(folder).ok())
        .collect()
}

/// Whether a file is there and really in one of these folders, wherever a
/// link or `..` in its path leads.
fn lies_in(file: &std::path::Path, roots: &[std::path::PathBuf]) -> bool {
    std::fs::canonicalize(file).is_ok_and(|real| roots.iter().any(|root| real.starts_with(root)))
}

impl Engine {
    pub(super) fn set_name(&mut self, name: String) {
        let name = name.trim().to_owned();
        let Some(client) = self.client.clone().filter(|_| !name.is_empty()) else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client.profile().set_push_name(&name).await {
                Ok(_) => Input::ProfileSaved("name"),
                Err(error) => Input::Error(format!("Couldn't change your name: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn set_picture(&mut self, path: Option<String>) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let me = self.me.clone().unwrap_or_default();
        // The old picture is looked up again once the new one is in.
        let _ = self.store.forget_avatar(&me);
        self.forget_full_picture(&me);
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let result = match path {
                Some(path) => match tokio::task::spawn_blocking(move || std::fs::read(path))
                    .await
                    .unwrap_or_else(|error| Err(std::io::Error::other(error)))
                {
                    Ok(bytes) => client
                        .profile()
                        .set_profile_picture(bytes)
                        .await
                        .map(|_| ()),
                    Err(error) => {
                        let _ = inputs
                            .send(Input::Error(format!("Couldn't read the picture: {error}")));
                        return;
                    }
                },
                None => client.profile().remove_profile_picture().await.map(|_| ()),
            };
            let input = match result {
                Ok(()) => Input::ProfileSaved("picture"),
                Err(error) => Input::Error(format!("Couldn't change the picture: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn get_privacy(&self) {
        let Some(client) = self.client.clone() else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            match client.fetch_privacy_settings().await {
                Ok(response) => {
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
                Err(error) => log::info!("privacy settings not read: {error}"),
            }
        });
    }

    pub(super) fn set_privacy(&mut self, category: String, value: String) {
        use whatsapp_rust::wacore::iq::privacy::{PrivacyCategory, PrivacyValue};
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        self.privacy_asked.ask(&category, &value, Instant::now());
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let (which, to) = (
                PrivacyCategory::from(category.as_str()),
                PrivacyValue::from(value.as_str()),
            );
            if let Err(error) = client.set_privacy_setting(which, to).await {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't change the privacy setting: {error}"
                )));
                let _ = inputs.send(Input::PrivacyRefused { category, value });
            }
            // What WhatsApp holds now, whichever way it went.
            super::privacy::refetch_privacy(&client, &inputs).await;
        });
    }

    pub(super) fn send_blocked(&self) {
        let mut people: Vec<BlockedPerson> = self
            .blocked
            .iter()
            .map(|id| blocked_person(&self.store, id))
            .collect();
        // Those with a name first, then by number, then who is neither.
        people.sort_by_key(|person| {
            (
                person.name.is_empty(),
                person.name.to_lowercase(),
                person.number.is_empty(),
                person.number.clone(),
                person.id.clone(),
            )
        });
        self.emit.emit(&Event::BlockedPeople { people });
    }

    /// `locked`: Locked chats is open. Shut, what is in them is counted with
    /// the rest, but neither they nor their files are listed.
    pub(super) fn send_storage_stats(&self, freed_bytes: u64, vacuumed: bool, locked: bool) {
        let entries = self.store.downloaded_media_entries().unwrap_or_default();
        let mut chat_names: HashMap<String, String> = HashMap::new();
        for entry in &entries {
            chat_names.entry(entry.chat.clone()).or_insert_with(|| {
                if self.is_me(&entry.chat) {
                    "You".to_owned()
                } else {
                    self.store.chat_name(&entry.chat)
                }
            });
        }
        let dir = self.dir.clone();
        let emit = self.emit.clone();
        let scan_gen = self.storage_scan_gen.clone();
        let turn = scan_gen.fetch_add(1, std::sync::atomic::Ordering::AcqRel) + 1;
        tokio::task::spawn_blocking(move || {
            let stats = compute_storage_stats(&dir, entries, &chat_names, locked);
            if scan_gen.load(std::sync::atomic::Ordering::Acquire) != turn {
                return;
            }
            emit.emit(&Event::StorageStats {
                db_bytes: stats.db_bytes,
                media_bytes: stats.media_bytes,
                other_bytes: stats.other_bytes,
                total_files: stats.total_files,
                freed_bytes,
                vacuumed,
                chats: stats.chats,
                largest: stats.largest,
            });
        });
    }

    pub(super) fn clear_media_cache(
        &mut self,
        chat: Option<String>,
        older_than_days: Option<u32>,
        id: Option<String>,
        locked: bool,
    ) {
        // One message's file alone (none, if it has none any more).
        let only = id.map(|id| {
            self.store
                .downloaded_media_entries()
                .unwrap_or_default()
                .into_iter()
                .find(|entry| entry.id == id && Some(&entry.chat) == chat.as_ref())
                .map(|entry| entry.media_path)
                .unwrap_or_default()
        });
        let before_ts = older_than_days.map(|days| {
            let now = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map(|d| d.as_secs() as i64)
                .unwrap_or(0);
            now.saturating_sub(i64::from(days) * 86_400)
        });
        // Files that came or were sent, and nothing else that is WinZap's: a
        // path in the archive may say anything (it can come from a backup),
        // and the archive's own key is in the folder above.
        let folders = [self.dir.join("media"), self.dir.join("outbox")];
        let roots = canonical(&folders);
        let is_media = |candidate: &std::path::Path| lies_in(candidate, &roots);
        let is_managed = |candidate: &std::path::Path| -> bool {
            if is_media(candidate) {
                return true;
            }
            // If the cached file was already removed manually, still clear stale DB entries
            // whose recorded path lives under WinZap's media folders (with no `..` segments).
            !candidate.exists()
                && folders.iter().any(|folder| candidate.starts_with(folder))
                && !candidate
                    .components()
                    .any(|c| matches!(c, std::path::Component::ParentDir))
        };
        let paths = match self
            .store
            .clear_media_paths(chat.as_deref(), before_ts, |raw| {
                only.as_deref().is_none_or(|path| path == raw)
                    && is_managed(std::path::Path::new(raw))
            }) {
            Ok(paths) => paths,
            Err(error) => {
                self.error(&format!("Couldn't delete the downloaded media: {error}"));
                return;
            }
        };
        let mut freed: u64 = 0;
        for raw in paths {
            let path = std::path::Path::new(&raw);
            if is_media(path)
                && let Ok(meta) = std::fs::metadata(path)
                && std::fs::remove_file(path).is_ok()
            {
                freed = freed.saturating_add(meta.len());
            }
            let wav_sibling = path.with_extension("play.wav");
            if is_media(&wav_sibling)
                && let Ok(meta) = std::fs::metadata(&wav_sibling)
                && std::fs::remove_file(&wav_sibling).is_ok()
            {
                freed = freed.saturating_add(meta.len());
            }
        }
        self.send_storage_stats(freed, false, locked);
    }

    pub(super) fn vacuum_database(&mut self, locked: bool) {
        let before = db_files_size(&self.dir);
        if let Err(error) = self.store.vacuum() {
            self.error(&format!("Couldn't compact the message archive: {error}"));
            return;
        }
        let after = db_files_size(&self.dir);
        self.send_storage_stats(before.saturating_sub(after), true, locked);
    }

    pub(super) fn export_backup(&mut self, path: String, password: String) {
        let snapshot = self
            .store
            .export_snapshot()
            .map_err(|e| format!("Couldn't copy the message archive: {e}"));
        let (mut plain, messages, chats) = match snapshot {
            Ok(data) => data,
            Err(error) => {
                self.emit.emit(&Event::BackupResult {
                    action: "export",
                    ok: false,
                    messages: 0,
                    chats: 0,
                    error: &error,
                });
                return;
            }
        };
        let inputs = self.inputs.clone();
        tokio::task::spawn_blocking(move || {
            let outcome = (|| -> Result<(u64, u64), String> {
                let sealed = crate::backup::seal(&plain, &password);
                crate::backup::zeroize_vec(&mut plain);
                let sealed = sealed?;
                let dest = std::path::Path::new(&path);
                if let Some(parent) = dest.parent()
                    && !parent.as_os_str().is_empty()
                {
                    std::fs::create_dir_all(parent)
                        .map_err(|e| format!("Couldn't create the backup folder: {e}"))?;
                }
                let partial = dest.with_extension("wzbak.new");
                std::fs::write(&partial, &sealed)
                    .map_err(|e| format!("Couldn't write the backup file: {e}"))?;
                if let Err(err) = std::fs::rename(&partial, dest) {
                    let _ = std::fs::remove_file(&partial);
                    return Err(format!("Couldn't save the backup file: {err}"));
                }
                Ok((messages, chats))
            })();
            let _ = inputs.send(Input::BackupExported(outcome));
        });
    }

    pub(super) fn backup_exported(&self, outcome: Result<(u64, u64), String>) {
        match outcome {
            Ok((messages, chats)) => self.emit.emit(&Event::BackupResult {
                action: "export",
                ok: true,
                messages,
                chats,
                error: "",
            }),
            Err(error) => self.emit.emit(&Event::BackupResult {
                action: "export",
                ok: false,
                messages: 0,
                chats: 0,
                error: &error,
            }),
        }
    }

    pub(super) fn import_backup(&mut self, path: String, password: String) {
        let inputs = self.inputs.clone();
        tokio::task::spawn_blocking(move || {
            let outcome = (|| -> Result<Vec<u8>, String> {
                let blob = std::fs::read(&path)
                    .map_err(|e| format!("Couldn't read the backup file: {e}"))?;
                crate::backup::open(&blob, &password)
            })();
            let _ = inputs.send(Input::BackupOpened(outcome));
        });
    }

    pub(super) fn backup_opened(&mut self, outcome: Result<Vec<u8>, String>) {
        let restored = outcome.and_then(|mut plain| {
            // A file's path is taken only where it is one of ours, still there.
            let roots = canonical(&["media", "outbox", "stickers"].map(|name| self.dir.join(name)));
            let result = self
                .store
                .import_snapshot(&plain, &|path| lies_in(std::path::Path::new(path), &roots))
                .map_err(|e| format!("Couldn't restore the backup: {e}"));
            crate::backup::zeroize_vec(&mut plain);
            result
        });
        match restored {
            Ok((messages, chats)) => {
                self.emit_chats();
                self.send_storage_stats(0, false, false);
                self.emit.emit(&Event::BackupResult {
                    action: "import",
                    ok: true,
                    messages,
                    chats,
                    error: "",
                });
            }
            Err(error) => self.emit.emit(&Event::BackupResult {
                action: "import",
                ok: false,
                messages: 0,
                chats: 0,
                error: &error,
            }),
        }
    }
}

/// Removes any plaintext temporary backup files that an older build could have
/// left behind on disk after a crash.
pub(super) fn sweep_legacy_backup_temps(dir: &std::path::Path) {
    for base in ["backup-export.tmp.db", "backup-import.tmp.db"] {
        for suffix in ["", "-wal", "-shm"] {
            let path = dir.join(format!("{base}{suffix}"));
            if path.exists() {
                let _ = std::fs::remove_file(path);
            }
        }
    }
}

#[derive(Debug, Serialize)]
pub(super) struct ChatStorageStat {
    pub chat: String,
    pub name: String,
    pub bytes: u64,
    pub files: u32,
}

/// Somebody we blocked. WhatsApp lists them by a private id (@lid), which
/// says nothing to anybody: they are sent by what is known of them.
#[derive(Debug, PartialEq, Serialize)]
pub(super) struct BlockedPerson {
    pub id: String,
    /// The address book's name, or the one they chose; empty for neither.
    pub name: String,
    /// Their number's id; empty when it isn't known.
    pub number: String,
}

fn blocked_person(store: &Store, id: &str) -> BlockedPerson {
    let number = if id.ends_with("@s.whatsapp.net") {
        id.to_owned()
    } else {
        store.alias(id).unwrap_or_default()
    };
    let known = |id: &str| store.contact(id).or_else(|| store.name(id));
    let name = known(id)
        .or_else(|| known(&number))
        .filter(|name| {
            // One that is only the id's or the number's digits is no name.
            let digits = name.trim_start_matches('+');
            [id, &number]
                .iter()
                .all(|id| id.split('@').next() != Some(digits))
        })
        .unwrap_or_default();
    BlockedPerson {
        id: id.to_owned(),
        name,
        number,
    }
}

#[derive(Debug, Serialize)]
pub(super) struct LargeMediaStat {
    pub chat: String,
    pub chat_name: String,
    pub id: String,
    pub kind: String,
    /// A document's own name; empty for what has none.
    pub name: String,
    pub path: String,
    pub bytes: u64,
    pub ts: i64,
}

fn db_files_size(dir: &std::path::Path) -> u64 {
    [
        "archive.db",
        "archive.db-wal",
        "archive.db-shm",
        "session.db",
        "session.db-wal",
        "session.db-shm",
    ]
    .iter()
    .filter_map(|name| std::fs::metadata(dir.join(name)).ok())
    .map(|meta| meta.len())
    .sum()
}

fn other_cache_size(dir: &std::path::Path) -> u64 {
    [
        "avatars",
        "speech",
        "notify-thumbs",
        "full-pictures",
        "link-thumbs",
        "stickers",
    ]
    .iter()
    .map(|name| dir_size(&dir.join(name)))
    .sum()
}

fn dir_size(path: &std::path::Path) -> u64 {
    let Ok(entries) = std::fs::read_dir(path) else {
        return 0;
    };
    let mut total: u64 = 0;
    for entry in entries.flatten() {
        let p = entry.path();
        if let Ok(meta) = entry.metadata() {
            if meta.is_file() {
                total = total.saturating_add(meta.len());
            } else if meta.is_dir() {
                total = total.saturating_add(dir_size(&p));
            }
        }
    }
    total
}

struct ComputedStorageStats {
    db_bytes: u64,
    media_bytes: u64,
    other_bytes: u64,
    total_files: u32,
    chats: Vec<ChatStorageStat>,
    largest: Vec<LargeMediaStat>,
}

fn compute_storage_stats(
    dir: &std::path::Path,
    entries: Vec<crate::store::StoredMediaEntry>,
    chat_names: &HashMap<String, String>,
    locked: bool,
) -> ComputedStorageStats {
    let db_bytes = db_files_size(dir);
    let other_bytes = other_cache_size(dir);

    let mut seen_paths = HashSet::new();
    let mut per_chat: HashMap<String, (u64, u32)> = HashMap::new();
    let mut largest: Vec<LargeMediaStat> = Vec::new();
    let mut media_bytes: u64 = 0;
    let mut total_files: u32 = 0;

    let stickers_root = std::fs::canonicalize(dir.join("stickers")).ok();
    let stickers_dir = dir.join("stickers");
    let is_inside_stickers = |candidate: &std::path::Path| -> bool {
        if let Some(ref root) = stickers_root
            && let Ok(canon) = std::fs::canonicalize(candidate)
            && canon.starts_with(root)
        {
            return true;
        }
        candidate.starts_with(&stickers_dir)
    };

    for entry in entries {
        let path = std::path::Path::new(&entry.media_path);
        // Stickers live in the shared stickers/ cache (counted under other_bytes)
        // and are intentionally kept when clearing chat media cache.
        if is_inside_stickers(path) {
            continue;
        }
        let Ok(meta) = std::fs::metadata(path) else {
            continue;
        };
        if !meta.is_file() {
            continue;
        }
        let mut size = meta.len();
        let wav_sibling = path.with_extension("play.wav");
        if let Ok(wav_meta) = std::fs::metadata(&wav_sibling)
            && wav_meta.is_file()
        {
            size = size.saturating_add(wav_meta.len());
        }
        if seen_paths.insert(entry.media_path.clone()) {
            media_bytes = media_bytes.saturating_add(size);
            total_files = total_files.saturating_add(1);
        }
        if entry.locked && !locked {
            continue;
        }
        let stat = per_chat.entry(entry.chat.clone()).or_insert((0, 0));
        stat.0 = stat.0.saturating_add(size);
        stat.1 = stat.1.saturating_add(1);

        let chat_name = chat_names
            .get(&entry.chat)
            .cloned()
            .unwrap_or_else(|| entry.chat.clone());
        largest.push(LargeMediaStat {
            chat: entry.chat,
            chat_name,
            id: entry.id,
            kind: entry.kind,
            name: entry.file_name,
            path: entry.media_path,
            bytes: size,
            ts: entry.ts,
        });
    }

    let mut chats: Vec<ChatStorageStat> = per_chat
        .into_iter()
        .map(|(chat, (bytes, files))| ChatStorageStat {
            name: chat_names
                .get(&chat)
                .cloned()
                .unwrap_or_else(|| chat.clone()),
            chat,
            bytes,
            files,
        })
        .collect();
    chats.sort_by(|a, b| b.bytes.cmp(&a.bytes).then_with(|| a.name.cmp(&b.name)));

    largest.sort_by(|a, b| b.bytes.cmp(&a.bytes).then_with(|| b.ts.cmp(&a.ts)));
    largest.truncate(50);

    ComputedStorageStats {
        db_bytes,
        media_bytes,
        other_bytes,
        total_files,
        chats,
        largest,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// The settings page listed blocked people as "123456@lid".
    #[test]
    fn a_blocked_person_is_told_of_by_name_and_number_never_by_a_private_id() {
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let person = |id: &str| {
            let BlockedPerson { name, number, .. } = blocked_person(&store, id);
            (name, number)
        };
        let (known, lid) = ("905550001122@s.whatsapp.net", "100000000000001@lid");
        // Nothing is known of either yet.
        assert_eq!(person(lid), (String::new(), String::new()));
        assert_eq!(person(known), (String::new(), known.to_owned()));
        // The name they chose; a name that is their number is none.
        store.set_name(lid, "Deniz").unwrap();
        store.set_name(known, "+905550001122").unwrap();
        assert_eq!(person(lid), ("Deniz".to_owned(), String::new()));
        assert_eq!(person(known), (String::new(), known.to_owned()));
        // Once the two are known to be one person, the address book's name.
        store.set_alias("100000000000002@lid", known).unwrap();
        store.set_contact(known, Some("Deniz Aydın")).unwrap();
        assert_eq!(
            person("100000000000002@lid"),
            ("Deniz Aydın".to_owned(), known.to_owned())
        );
    }

    #[test]
    fn compute_storage_stats_counts_media_and_play_wav_skipping_stickers() {
        let dir = std::env::temp_dir().join(format!(
            "winzap-storage-stats-{}",
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        let media = dir.join("media");
        let stickers = dir.join("stickers");
        std::fs::create_dir_all(&media).unwrap();
        std::fs::create_dir_all(&stickers).unwrap();
        std::fs::write(dir.join("archive.db"), vec![0u8; 100]).unwrap();
        let voice = media.join("v1.ogg");
        let wav = media.join("v1.play.wav");
        let sticker = stickers.join("s1.webp");
        std::fs::write(&voice, vec![0u8; 200]).unwrap();
        std::fs::write(&wav, vec![0u8; 300]).unwrap();
        std::fs::write(&sticker, vec![0u8; 400]).unwrap();
        let hidden = media.join("p1.jpg");
        std::fs::write(&hidden, vec![0u8; 600]).unwrap();

        let chat_a = "905551112233@s.whatsapp.net".to_owned();
        let chat_b = "905551112244@s.whatsapp.net".to_owned();
        let chat_c = "905551112255@s.whatsapp.net".to_owned();
        let names = HashMap::from([
            (chat_a.clone(), "Ada".to_owned()),
            (chat_b.clone(), "Bora".to_owned()),
        ]);
        let entries = vec![
            crate::store::StoredMediaEntry {
                chat: chat_a.clone(),
                id: "m1".to_owned(),
                kind: "audio".to_owned(),
                file_name: String::new(),
                media_path: voice.to_string_lossy().into_owned(),
                ts: 10,
                locked: false,
            },
            // Same file referenced by another chat should be counted once globally.
            crate::store::StoredMediaEntry {
                chat: chat_b.clone(),
                id: "m2".to_owned(),
                kind: "audio".to_owned(),
                file_name: String::new(),
                media_path: voice.to_string_lossy().into_owned(),
                ts: 20,
                locked: false,
            },
            crate::store::StoredMediaEntry {
                chat: chat_a.clone(),
                id: "m3".to_owned(),
                kind: "sticker".to_owned(),
                file_name: String::new(),
                media_path: sticker.to_string_lossy().into_owned(),
                ts: 30,
                locked: false,
            },
            crate::store::StoredMediaEntry {
                chat: chat_c.clone(),
                id: "m4".to_owned(),
                kind: "image".to_owned(),
                file_name: String::new(),
                media_path: hidden.to_string_lossy().into_owned(),
                ts: 40,
                locked: true,
            },
        ];

        let stats = compute_storage_stats(&dir, entries.clone(), &names, false);
        let opened = compute_storage_stats(&dir, entries, &names, true);
        let _ = std::fs::remove_dir_all(&dir);

        assert_eq!(stats.db_bytes, 100);
        assert_eq!(stats.other_bytes, 400);
        assert_eq!(stats.media_bytes, 1100);
        assert_eq!(stats.total_files, 2);
        assert_eq!(stats.chats.len(), 2);
        assert_eq!(stats.largest.len(), 2);
        assert_eq!(stats.largest[0].bytes, 500);
        // A locked chat's: in the sum always, listed once they are open.
        assert!(stats.chats.iter().all(|chat| chat.chat != chat_c));
        assert!(stats.largest.iter().all(|file| file.chat != chat_c));
        assert_eq!(opened.media_bytes, stats.media_bytes);
        assert_eq!(opened.chats[0].chat, chat_c);
        assert_eq!(opened.largest[0].bytes, 600);
    }
}
