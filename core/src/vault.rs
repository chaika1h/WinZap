//! The archive's and the session's encryption at rest.
//!
//! Both are SQLCipher databases (AES-256, every page authenticated) under one
//! key: 32 random bytes made the first time, kept in `database.key` sealed by
//! Windows for this user (DPAPI, as browsers keep their saved passwords). A copy
//! of the data folder (a backup, a synced folder, the disk read from another
//! system or another Windows account) can't be read without this user's Windows
//! sign-in. What runs as this same user can still ask Windows for the key: it
//! keeps the data from leaving with the files, not from programs the user runs.
//!
//! Plain databases from before are encrypted in place once, before anything
//! opens them. A key Windows can no longer unseal (the folder copied to another
//! PC or account, Windows reinstalled) leaves the old databases unreadable:
//! they are moved aside and WinZap starts afresh, as a new link.

use std::path::{Path, PathBuf};

use rusqlite::Connection;

/// The databases kept under the key, in the data folder.
pub const DATABASES: [&str; 2] = ["archive.db", "session.db"];

const KEY_FILE: &str = "database.key";
const PLAIN_HEADER: &[u8; 16] = b"SQLite format 3\0";

/// The 256-bit key both databases are encrypted with.
#[derive(Clone)]
pub struct DbKey([u8; 32]);

impl DbKey {
    /// SQLCipher's raw-key pragma: the key itself, no passphrase derivation.
    pub fn pragma(&self) -> String {
        format!("PRAGMA key = \"x'{}'\";", self.hex())
    }

    /// Attaches a database under this key as `name`, made if it isn't there.
    pub fn attach(&self, path: &Path, name: &str) -> String {
        let path = path.to_string_lossy().replace('\'', "''");
        format!(
            "ATTACH DATABASE '{path}' AS {name} KEY \"x'{}'\";",
            self.hex()
        )
    }

    pub fn random() -> Result<Self, String> {
        let mut bytes = [0u8; 32];
        getrandom::fill(&mut bytes)
            .map_err(|error| format!("no random bytes for the key: {error}"))?;
        Ok(Self(bytes))
    }

    fn hex(&self) -> String {
        self.0.iter().map(|byte| format!("{byte:02X}")).collect()
    }

    #[cfg(test)]
    pub fn for_tests(byte: u8) -> Self {
        Self([byte; 32])
    }
}

impl Drop for DbKey {
    fn drop(&mut self) {
        for byte in &mut self.0 {
            // SAFETY: `byte` is a valid mutable reference to our own key bytes.
            unsafe { std::ptr::write_volatile(byte, 0) };
        }
        std::sync::atomic::compiler_fence(std::sync::atomic::Ordering::SeqCst);
    }
}

impl std::fmt::Debug for DbKey {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("DbKey(..)")
    }
}

/// Why a key can't be unsealed.
#[cfg_attr(not(windows), allow(dead_code))]
#[derive(Debug, PartialEq)]
enum Unsealing {
    /// It isn't this Windows user's, or is damaged: it never will be.
    NotOurs,
    /// Windows couldn't just now.
    Failed(String),
}

/// How long Windows is left alone before it is asked again, each time.
const UNSEAL_AGAIN_AFTER: [std::time::Duration; 4] = [
    std::time::Duration::from_millis(100),
    std::time::Duration::from_millis(400),
    std::time::Duration::from_millis(1000),
    std::time::Duration::from_millis(2500),
];

/// The key in what was kept; none when it can never be read here. Anything
/// else is an error to stop at: the archive would be set aside, and WinZap
/// linked anew, for a moment's trouble of Windows'.
fn unsealed(
    sealed: &[u8],
    unseal: impl Fn(&[u8]) -> Result<Vec<u8>, Unsealing>,
    waits: impl IntoIterator<Item = std::time::Duration>,
) -> Result<Option<DbKey>, String> {
    let mut waits = waits.into_iter();
    loop {
        match unseal(sealed) {
            Ok(bytes) => return Ok(<[u8; 32]>::try_from(bytes).ok().map(DbKey)),
            Err(Unsealing::NotOurs) => return Ok(None),
            Err(Unsealing::Failed(why)) => match waits.next() {
                Some(wait) => std::thread::sleep(wait),
                None => return Err(format!("Windows didn't unlock its key: {why}")),
            },
        }
    }
}

/// The key, made the first time; then the databases readied for it: plain
/// ones encrypted, unreadable ones moved aside. True with it when there was an
/// archive here that can't be read any more.
pub fn open(dir: &Path) -> Result<(DbKey, bool), String> {
    let file = dir.join(KEY_FILE);
    let mut started_afresh = false;
    let key = match std::fs::read(&file) {
        Ok(sealed) => match unsealed(&sealed, unseal, UNSEAL_AGAIN_AFTER)? {
            Some(key) => key,
            None => {
                log::warn!("the database key can't be unsealed here: starting afresh");
                set_aside(dir, &file);
                started_afresh = true;
                make_key(&file)?
            }
        },
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
            // Encrypted databases with no key for them can't be read either.
            for name in DATABASES {
                let path = dir.join(name);
                if path.exists() && !is_plain(&path) {
                    log::warn!("{name} is encrypted but its key is gone: set aside");
                    set_aside_database(&path);
                    started_afresh = true;
                }
            }
            make_key(&file)?
        }
        Err(error) => return Err(format!("the database key can't be read: {error}")),
    };
    for name in DATABASES {
        let path = dir.join(name);
        finish_interrupted(&path);
        if is_plain(&path) {
            encrypt_in_place(&path, &key)
                .map_err(|error| format!("{name} couldn't be encrypted: {error}"))?;
            log::info!("{name} encrypted");
        }
    }
    Ok((key, started_afresh))
}

fn make_key(file: &Path) -> Result<DbKey, String> {
    let key = DbKey::random()?;
    let sealed = seal(&key.0)?;
    // Written whole, then moved into place: never a half-written key.
    let partial = file.with_extension("key.new");
    std::fs::write(&partial, sealed)
        .map_err(|error| format!("the database key can't be saved: {error}"))?;
    std::fs::rename(&partial, file)
        .map_err(|error| format!("the database key can't be saved: {error}"))?;
    Ok(key)
}

/// The key that can't be unsealed, and the databases it was for, moved aside.
fn set_aside(dir: &Path, file: &Path) {
    for name in DATABASES {
        set_aside_database(&dir.join(name));
    }
    let _ = std::fs::rename(file, aside(file));
}

fn set_aside_database(path: &Path) {
    for (from, _) in with_journals(path) {
        if from.exists() {
            let _ = std::fs::rename(&from, aside(&from));
        }
    }
}

/// `name` → `name.unreadable-<seconds>`.
fn aside(path: &Path) -> PathBuf {
    let seconds = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|elapsed| elapsed.as_secs())
        .unwrap_or(0);
    let mut name = path.as_os_str().to_owned();
    name.push(format!(".unreadable-{seconds}"));
    PathBuf::from(name)
}

/// The database and its WAL and shared-memory files, with their suffix.
fn with_journals(path: &Path) -> [(PathBuf, &'static str); 3] {
    ["", "-wal", "-shm"].map(|suffix| {
        let mut name = path.as_os_str().to_owned();
        name.push(suffix);
        (PathBuf::from(name), suffix)
    })
}

/// Whether a database file is a plain SQLite one (SQLCipher's start with
/// random bytes instead of SQLite's header).
pub fn is_plain(path: &Path) -> bool {
    use std::io::Read as _;
    let mut header = [0u8; 16];
    std::fs::File::open(path)
        .and_then(|mut file| file.read_exact(&mut header))
        .is_ok_and(|()| &header == PLAIN_HEADER)
}

/// A plain database made an encrypted one, with everything in it (its
/// tables, indexes, user version and vacuum mode), then put in its place.
/// The plain file goes only once the encrypted one is complete.
pub fn encrypt_in_place(path: &Path, key: &DbKey) -> Result<(), String> {
    let mut encrypted = path.as_os_str().to_owned();
    encrypted.push(".encrypting");
    let encrypted = PathBuf::from(encrypted);
    for (leftover, _) in with_journals(&encrypted) {
        let _ = std::fs::remove_file(leftover);
    }
    {
        let db = Connection::open(path).map_err(|error| error.to_string())?;
        // What the WAL holds goes into the file first.
        db.execute_batch("PRAGMA wal_checkpoint(TRUNCATE);")
            .map_err(|error| error.to_string())?;
        let version: i64 = db
            .query_row("PRAGMA user_version", [], |row| row.get(0))
            .map_err(|error| error.to_string())?;
        let vacuum: i64 = db
            .query_row("PRAGMA auto_vacuum", [], |row| row.get(0))
            .map_err(|error| error.to_string())?;
        db.execute_batch(&format!(
            "{}
             PRAGMA encrypted.auto_vacuum = {vacuum};",
            key.attach(&encrypted, "encrypted")
        ))
        .map_err(|error| error.to_string())?;
        db.query_row("SELECT sqlcipher_export('encrypted')", [], |_| Ok(()))
            .map_err(|error| error.to_string())?;
        db.execute_batch(&format!(
            "PRAGMA encrypted.user_version = {version};
             DETACH DATABASE encrypted;"
        ))
        .map_err(|error| error.to_string())?;
    }
    // The plain file steps aside (its journals, emptied above, go), the
    // encrypted one takes its name, then the plain one goes.
    let plain = plain_copy(path);
    std::fs::rename(path, &plain).map_err(|error| error.to_string())?;
    for (journal, suffix) in with_journals(path) {
        if !suffix.is_empty() {
            let _ = std::fs::remove_file(journal);
        }
    }
    std::fs::rename(&encrypted, path).map_err(|error| error.to_string())?;
    for (journal, suffix) in with_journals(&encrypted) {
        if !suffix.is_empty() {
            let _ = std::fs::remove_file(journal);
        }
    }
    let _ = std::fs::remove_file(plain);
    Ok(())
}

/// `name.plain`: a plain database while its encrypted copy takes its place.
fn plain_copy(path: &Path) -> PathBuf {
    let mut name = path.as_os_str().to_owned();
    name.push(".plain");
    PathBuf::from(name)
}

/// An encryption cut short (WinZap closed, the PC off) between its steps:
/// the plain copy goes once the encrypted one is in place, or comes back
/// (to be encrypted again) when it never got there.
fn finish_interrupted(path: &Path) {
    let plain = plain_copy(path);
    if !plain.exists() {
        return;
    }
    if path.exists() && !is_plain(path) {
        let _ = std::fs::remove_file(plain);
    } else if !path.exists() {
        let _ = std::fs::rename(plain, path);
    }
}

/// Opens an encrypted database (made if new) with the key, and checks the
/// key fits before anything else reads it.
pub fn connect(path: &Path, key: &DbKey) -> rusqlite::Result<Connection> {
    let db = Connection::open(path)?;
    db.execute_batch(&key.pragma())?;
    db.busy_timeout(std::time::Duration::from_secs(5))?;
    db.query_row("SELECT count(*) FROM sqlite_master", [], |_| Ok(()))?;
    Ok(db)
}

/// The WhatsApp library's session store, encrypted with the key: each of its
/// connections is keyed by its hook before the library reads anything of
/// the file (its pragmas, its migrations), then checked.
pub async fn open_session(
    path: &Path,
    key: &DbKey,
) -> Result<whatsapp_rust::store::SqliteStore, String> {
    // A key that doesn't fit says so at once (the library's pool would
    // try again and again for half a minute first).
    if path.exists() {
        connect(path, key).map_err(|error| format!("the session can't be read: {error}"))?;
    }
    let pragma = key.pragma();
    let config =
        whatsapp_rust::store::SqliteDatabaseConfig::default().with_connection_init(move |conn| {
            use diesel::RunQueryDsl as _;
            diesel::sql_query(pragma.as_str()).execute(conn)?;
            // `with_connection_init` runs before sqlite-storage sets its own
            // `PRAGMA busy_timeout`, so set it before touching `sqlite_master`
            // — otherwise r2d2 connection refreshes during active writes or
            // offline drains fail immediately with `database is locked`.
            diesel::sql_query("PRAGMA busy_timeout = 30000;").execute(conn)?;
            diesel::sql_query("SELECT count(*) FROM sqlite_master").execute(conn)?;
            Ok(())
        });
    let database = whatsapp_rust::store::SqliteDatabase::open(&path.to_string_lossy(), config)
        .await
        .map_err(|error| error.to_string())?;
    Ok(database.store(1))
}

#[cfg(windows)]
fn seal(bytes: &[u8]) -> Result<Vec<u8>, String> {
    dpapi(bytes, true).map_err(|error| error.to_string())
}

#[cfg(windows)]
fn unseal(bytes: &[u8]) -> Result<Vec<u8>, Unsealing> {
    // ERROR_INVALID_DATA, NTE_BAD_DATA and NTE_BAD_KEY_STATE: sealed for
    // another user or by another Windows, or not as it was written.
    const NOT_OURS: [i32; 3] = [13, 0x8009_0005_u32 as i32, 0x8009_000B_u32 as i32];
    dpapi(bytes, false).map_err(|error| match error.raw_os_error() {
        Some(code) if NOT_OURS.contains(&code) => Unsealing::NotOurs,
        _ => Unsealing::Failed(error.to_string()),
    })
}

/// Windows' data protection for this user: CryptProtectData to seal,
/// CryptUnprotectData to unseal, never asking anything on screen.
#[cfg(windows)]
fn dpapi(bytes: &[u8], protect: bool) -> std::io::Result<Vec<u8>> {
    use windows_sys::Win32::Foundation::{HLOCAL, LocalFree};
    use windows_sys::Win32::Security::Cryptography::{
        CRYPT_INTEGER_BLOB, CRYPTPROTECT_UI_FORBIDDEN, CryptProtectData, CryptUnprotectData,
    };
    const ENTROPY: &[u8] = b"WinZap database key";
    let input = CRYPT_INTEGER_BLOB {
        cbData: u32::try_from(bytes.len()).map_err(std::io::Error::other)?,
        pbData: bytes.as_ptr().cast_mut(),
    };
    let entropy = CRYPT_INTEGER_BLOB {
        cbData: ENTROPY.len() as u32,
        pbData: ENTROPY.as_ptr().cast_mut(),
    };
    let mut output = CRYPT_INTEGER_BLOB {
        cbData: 0,
        pbData: std::ptr::null_mut(),
    };
    // SAFETY: blobs pointing at live buffers; Windows allocates the output,
    // freed below with LocalFree as its documentation says.
    let done = unsafe {
        if protect {
            CryptProtectData(
                &input,
                std::ptr::null(),
                &entropy,
                std::ptr::null(),
                std::ptr::null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
        } else {
            CryptUnprotectData(
                &input,
                std::ptr::null_mut(),
                &entropy,
                std::ptr::null(),
                std::ptr::null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
        }
    };
    if done == 0 || output.pbData.is_null() {
        return Err(std::io::Error::last_os_error());
    }
    // SAFETY: Windows' output buffer of `cbData` bytes, copied then freed.
    let result =
        unsafe { std::slice::from_raw_parts(output.pbData, output.cbData as usize) }.to_vec();
    // SAFETY: allocated by Windows for this call. Cleared first, by writes that
    // aren't left out for never being read: the archive's key may be in it.
    unsafe {
        for at in 0..output.cbData as usize {
            output.pbData.add(at).write_volatile(0);
        }
        LocalFree(output.pbData as HLOCAL);
    }
    Ok(result)
}

/// Elsewhere (the tests, on Linux), the key is kept as it is: Windows'
/// protection is what seals it on the PCs WinZap runs on.
#[cfg(not(windows))]
fn seal(bytes: &[u8]) -> Result<Vec<u8>, String> {
    Ok(bytes.to_vec())
}

#[cfg(not(windows))]
fn unseal(bytes: &[u8]) -> Result<Vec<u8>, Unsealing> {
    Ok(bytes.to_vec())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_moments_trouble_of_windows_does_not_set_the_archive_aside() {
        let at_once = [std::time::Duration::ZERO; 3];
        let asked = std::cell::Cell::new(0);
        let later = |sealed: &[u8]| {
            asked.set(asked.get() + 1);
            if asked.get() < 3 {
                return Err(Unsealing::Failed("busy".to_owned()));
            }
            Ok(sealed.to_vec())
        };
        assert!(unsealed(&[7; 32], later, at_once).unwrap().is_some());
        assert_eq!(asked.get(), 3);
        // Still not: an error, and nothing is set aside.
        let never = |_: &[u8]| Err(Unsealing::Failed("busy".to_owned()));
        assert!(unsealed(&[7; 32], never, at_once).is_err());
        // Another user's, or not a key any more: it never can be.
        let theirs = |_: &[u8]| Err(Unsealing::NotOurs);
        assert!(unsealed(&[7; 32], theirs, at_once).unwrap().is_none());
        let short = |_: &[u8]| Ok(vec![7; 5]);
        assert!(unsealed(&[7; 32], short, at_once).unwrap().is_none());
    }

    struct Folder(PathBuf);

    impl Folder {
        fn new(name: &str) -> Self {
            let path =
                std::env::temp_dir().join(format!("winzap-vault-{name}-{}", std::process::id()));
            let _ = std::fs::remove_dir_all(&path);
            std::fs::create_dir_all(&path).unwrap();
            Folder(path)
        }
    }

    impl Drop for Folder {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn a_plain_archive_is_encrypted_in_place_and_reads_back_with_the_key() {
        let folder = Folder::new("migrate");
        let path = folder.0.join("archive.db");
        {
            let db = Connection::open(&path).unwrap();
            db.execute_batch(
                "PRAGMA journal_mode = WAL;
                 PRAGMA user_version = 7;
                 CREATE TABLE messages (id TEXT PRIMARY KEY, text TEXT);
                 CREATE INDEX by_text ON messages (text);
                 INSERT INTO messages VALUES ('a', 'a secret only the key reads');",
            )
            .unwrap();
        }
        assert!(is_plain(&path));
        let (key, _) = open(&folder.0).unwrap();
        assert!(!is_plain(&path), "encrypted now");
        let raw = std::fs::read(&path).unwrap();
        assert!(
            !raw.windows(b"a secret".len())
                .any(|part| part == b"a secret"),
            "nothing of it in the clear"
        );
        let db = connect(&path, &key).unwrap();
        let text: String = db
            .query_row("SELECT text FROM messages WHERE id = 'a'", [], |row| {
                row.get(0)
            })
            .unwrap();
        assert_eq!(text, "a secret only the key reads");
        let version: i64 = db
            .query_row("PRAGMA user_version", [], |row| row.get(0))
            .unwrap();
        assert_eq!(version, 7);
        let indexes: i64 = db
            .query_row(
                "SELECT count(*) FROM sqlite_master WHERE name = 'by_text'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(indexes, 1);
        // No plain copy left beside it.
        let left: Vec<String> = std::fs::read_dir(&folder.0)
            .unwrap()
            .flatten()
            .map(|entry| entry.file_name().to_string_lossy().into_owned())
            .filter(|name| {
                name.starts_with("archive.db.")
                    && !name.ends_with("-wal")
                    && !name.ends_with("-shm")
            })
            .collect();
        assert!(left.is_empty(), "left behind: {left:?}");
        assert!(!plain_copy(&path).exists());
        // The same key next time; a wrong one reads nothing.
        drop(db);
        let (again, _) = open(&folder.0).unwrap();
        assert!(connect(&path, &again).is_ok());
        assert!(connect(&path, &DbKey::for_tests(7)).is_err());
    }

    /// `testdata/sqlcipher-4.14.db` was written by SQLCipher 4.14.0 (SQLite
    /// 3.51.3, with src/cipher.rs as its crypto), as WinZap 0.9.43 and
    /// before wrote the archive and the session. A newer SQLCipher, or a
    /// change to src/cipher.rs, must still read every page of it.
    #[test]
    fn a_database_an_older_sqlcipher_wrote_still_reads() {
        let folder = Folder::new("older");
        let path = folder.0.join("older.db");
        std::fs::write(&path, include_bytes!("testdata/sqlcipher-4.14.db")).unwrap();
        let db = connect(&path, &DbKey::for_tests(7)).unwrap();
        // Each page's HMAC, then SQLite's own structure.
        let damaged: Vec<String> = db
            .prepare("PRAGMA cipher_integrity_check")
            .unwrap()
            .query_map([], |row| row.get(0))
            .unwrap()
            .collect::<rusqlite::Result<_>>()
            .unwrap();
        assert!(damaged.is_empty(), "{damaged:?}");
        let integrity: String = db
            .query_row("PRAGMA integrity_check", [], |row| row.get(0))
            .unwrap();
        assert_eq!(integrity, "ok");
        let version: i64 = db
            .query_row("PRAGMA user_version", [], |row| row.get(0))
            .unwrap();
        assert_eq!(version, 3);
        let count: i64 = db
            .query_row("SELECT count(*) FROM messages", [], |row| row.get(0))
            .unwrap();
        assert_eq!(count, 60);
        let text: String = db
            .query_row("SELECT text FROM messages WHERE id = 'm59'", [], |row| {
                row.get(0)
            })
            .unwrap();
        assert_eq!(text, "Mesaj 59: çay içelim mi, kahve 413");
        // Its FTS5 (trigram) index, as chat search reads one.
        let found: Vec<String> = db
            .prepare(
                "SELECT m.id FROM messages_fts f JOIN messages m ON m.rowid = f.rowid
                 WHERE messages_fts MATCH '\"kahve 413\"'",
            )
            .unwrap()
            .query_map([], |row| row.get(0))
            .unwrap()
            .collect::<rusqlite::Result<_>>()
            .unwrap();
        assert_eq!(found, ["m59"]);
        let all: i64 = db
            .query_row(
                "SELECT count(*) FROM messages_fts WHERE messages_fts MATCH '\"çay\"'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(all, 60);
        assert!(
            connect(&path, &DbKey::for_tests(8)).is_err(),
            "only with its key"
        );
    }

    #[test]
    fn encrypted_databases_without_their_key_are_set_aside() {
        let folder = Folder::new("lost");
        let path = folder.0.join("session.db");
        {
            let db = connect(&path, &DbKey::for_tests(1)).unwrap();
            db.execute_batch("CREATE TABLE t (x); INSERT INTO t VALUES (1);")
                .unwrap();
        }
        assert!(!is_plain(&path));
        let (key, _) = open(&folder.0).unwrap();
        assert!(
            !path.exists(),
            "moved aside, not opened with a key it can't fit"
        );
        assert!(connect(&path, &key).is_ok(), "a new one starts");
    }

    #[test]
    fn an_encryption_cut_short_is_finished_or_undone() {
        let folder = Folder::new("cut");
        let path = folder.0.join("archive.db");
        // Cut after the plain copy stepped aside, before the encrypted one came.
        {
            let db = Connection::open(plain_copy(&path)).unwrap();
            db.execute_batch("CREATE TABLE t (x); INSERT INTO t VALUES ('kept');")
                .unwrap();
        }
        let (key, _) = open(&folder.0).unwrap();
        let db = connect(&path, &key).unwrap();
        let kept: String = db
            .query_row("SELECT x FROM t", [], |row| row.get(0))
            .unwrap();
        assert_eq!(kept, "kept");
        assert!(!plain_copy(&path).exists());
    }

    #[tokio::test]
    async fn the_session_store_opens_encrypted_and_again_with_its_key() {
        let folder = Folder::new("session");
        let path = folder.0.join("session.db");
        let key = DbKey::for_tests(3);
        {
            let store = open_session(&path, &key)
                .await
                .expect("made, keyed, migrated");
            drop(store);
        }
        assert!(
            path.exists() && !is_plain(&path),
            "the library's file is encrypted"
        );
        let raw = std::fs::read(&path).unwrap();
        assert!(
            !raw.windows(b"__diesel_schema_migrations".len())
                .any(|part| part == b"__diesel_schema_migrations"),
            "not even its tables' names in the clear"
        );
        assert!(open_session(&path, &key).await.is_ok(), "opens again");
        assert!(
            open_session(&path, &DbKey::for_tests(4)).await.is_err(),
            "not with another key"
        );
    }

    struct Saved;

    #[async_trait::async_trait]
    impl whatsapp_rust::InboundDurabilityHook for Saved {
        async fn on_messages(
            &self,
            _client: std::sync::Arc<whatsapp_rust::Client>,
            _batch: &[whatsapp_rust::types::events::InboundMessage],
        ) -> whatsapp_rust::HookResult {
            Ok(())
        }
    }

    #[tokio::test]
    async fn the_session_store_can_hold_messages_until_they_are_saved() {
        // The library tries the store out before it lets messages wait for
        // WinZap's saves (save_first.rs), and refuses a store that can't.
        let folder = Folder::new("hook");
        let store = open_session(&folder.0.join("session.db"), &DbKey::for_tests(7))
            .await
            .unwrap();
        let bot = whatsapp_rust::bot::Bot::builder()
            .with_backend(store)
            .with_inbound_durability_hook(Saved)
            .build()
            .await;
        if let Err(error) = bot {
            panic!("the encrypted store was refused: {error}");
        }
    }

    #[tokio::test]
    async fn connect_and_open_session_wait_through_brief_exclusive_lock() {
        let folder = Folder::new("locked");
        let path = folder.0.join("session.db");
        let key = DbKey::for_tests(9);
        {
            let store = open_session(&path, &key).await.expect("initial open");
            drop(store);
        }

        // Hold an exclusive transaction briefly on another thread so any
        // `sqlite_master` check running with `busy_timeout = 0` would fail
        // immediately with `database is locked`.
        let lock_path = path.clone();
        let lock_key = key.clone();
        let (locked_tx, locked_rx) = std::sync::mpsc::channel();
        let holder = std::thread::spawn(move || {
            let db = connect(&lock_path, &lock_key).expect("holder opens");
            db.execute_batch("BEGIN EXCLUSIVE;")
                .expect("exclusive lock");
            let _ = locked_tx.send(());
            std::thread::sleep(std::time::Duration::from_millis(120));
            db.execute_batch("COMMIT;").expect("release lock");
        });
        locked_rx.recv().expect("holder acquired exclusive lock");

        let store = open_session(&path, &key)
            .await
            .expect("open_session waits through brief lock");
        drop(store);
        holder.join().expect("holder thread finished");
    }
}
