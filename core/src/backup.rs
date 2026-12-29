//! Portable password-protected archive backup format (`.wzbak`).
//!
//! Layout:
//! - `magic`   (4 bytes):  `b"WZBK"`
//! - `version` (4 bytes):  little-endian `u32` (`2` for new backups; `1` supported on open)
//! - `rounds`  (4 bytes):  little-endian `u32` (`600_000` for v2)
//! - `salt`    (16 bytes): random PBKDF2 salt
//! - `nonce`   (12 bytes): random AES-256-CTR nonce (counter starts at 1)
//! - `body`    (N bytes):  AES-256-CTR ciphertext of the SQLite snapshot
//! - `tag`     (32 bytes): HMAC-SHA256 over `header || body` (Encrypt-then-MAC)
//!
//! Version 2 derives a single 32-byte master key via PBKDF2-HMAC-SHA256
//! (avoiding the two-block PBKDF2 asymmetry where an attacker only computes
//! one block to test the MAC) and expands independent 32-byte encryption and
//! authentication keys via domain-separated HMAC-SHA256. All key buffers are
//! zeroized on drop.

use std::io::{Read, Write};
use std::path::{Path, PathBuf};

use aes::Aes256;
use aes::cipher::BlockCipherEncrypt;
use hmac::{Hmac, KeyInit, Mac};
use rusqlite::Connection;

use crate::cipher::pbkdf2;
use crate::vault::DbKey;

const MAGIC: &[u8; 4] = b"WZBK";
const VERSION_V1: u32 = 1;
const VERSION_V2: u32 = 2;
const DEFAULT_ROUNDS: u32 = 600_000;
pub(crate) const MIN_ROUNDS: u32 = 10_000;
const MAX_ROUNDS: u32 = 5_000_000;
pub const MIN_PASSWORD_CHARS: usize = 10;
const SALT_LEN: usize = 16;
const NONCE_LEN: usize = 12;
const HEADER_LEN: usize = 4 + 4 + 4 + SALT_LEN + NONCE_LEN; // 40 bytes
const TAG_LEN: usize = 32;
const SQLITE_MAGIC: &[u8; 16] = b"SQLite format 3\0";

struct ZeroizingBuf<const N: usize>([u8; N]);

impl<const N: usize> Drop for ZeroizingBuf<N> {
    fn drop(&mut self) {
        for byte in &mut self.0 {
            // SAFETY: volatile zeroization prevents dead-store elimination.
            unsafe { std::ptr::write_volatile(byte, 0) };
        }
        std::sync::atomic::compiler_fence(std::sync::atomic::Ordering::SeqCst);
    }
}

/// Derives `(enc_key, mac_key)` for v2 in a single PBKDF2 block (32 bytes)
/// followed by domain-separated HMAC-SHA256 expansion.
fn derive_keys_v2(
    password: &str,
    salt: &[u8],
    rounds: u32,
) -> Result<(ZeroizingBuf<32>, ZeroizingBuf<32>), String> {
    let mut master = ZeroizingBuf([0u8; 32]);
    if !pbkdf2::<Hmac<sha2::Sha256>>(password.as_bytes(), salt, rounds, &mut master.0) {
        return Err("Key derivation failed.".to_owned());
    }
    let enc = ZeroizingBuf(compute_tag(&master.0, b"winzap-backup-enc-v2")?);
    let mac = ZeroizingBuf(compute_tag(&master.0, b"winzap-backup-mac-v2")?);
    Ok((enc, mac))
}

/// Legacy v1 key derivation (64-byte two-block PBKDF2) kept for opening older backups.
fn derive_keys_v1(
    password: &str,
    salt: &[u8],
    rounds: u32,
) -> Result<(ZeroizingBuf<32>, ZeroizingBuf<32>), String> {
    let mut keys = ZeroizingBuf([0u8; 64]);
    if !pbkdf2::<Hmac<sha2::Sha256>>(password.as_bytes(), salt, rounds, &mut keys.0) {
        return Err("Key derivation failed.".to_owned());
    }
    let mut enc = ZeroizingBuf([0u8; 32]);
    let mut mac = ZeroizingBuf([0u8; 32]);
    enc.0.copy_from_slice(&keys.0[..32]);
    mac.0.copy_from_slice(&keys.0[32..]);
    Ok((enc, mac))
}

/// Writes what it is given as a v2 backup without holding it: a page comes
/// in, goes out encrypted and is forgotten.
struct Sealer<W> {
    out: W,
    stream: Stream,
    /// Of nothing yet, to go over what was written with.
    blank: Hmac<sha2::Sha256>,
    mac: Hmac<sha2::Sha256>,
    page: Vec<u8>,
}

impl<W: Write> Sealer<W> {
    fn new(mut out: W, password: &str, rounds: u32) -> Result<Self, String> {
        let mut salt = [0u8; SALT_LEN];
        let mut nonce = [0u8; NONCE_LEN];
        getrandom::fill(&mut salt).map_err(|e| format!("Random generator failed: {e}"))?;
        getrandom::fill(&mut nonce).map_err(|e| format!("Random generator failed: {e}"))?;
        let (enc_key, mac_key) = derive_keys_v2(password, &salt, rounds)?;

        let mut header = Vec::with_capacity(HEADER_LEN);
        header.extend_from_slice(MAGIC);
        header.extend_from_slice(&VERSION_V2.to_le_bytes());
        header.extend_from_slice(&rounds.to_le_bytes());
        header.extend_from_slice(&salt);
        header.extend_from_slice(&nonce);
        out.write_all(&header).map_err(unwritten)?;
        let blank = mac_with(&mac_key.0)?;
        let mut mac = blank.clone();
        mac.update(&header);
        Ok(Self {
            out,
            stream: Stream::new(&enc_key.0, nonce)?,
            blank,
            mac,
            page: Vec::new(),
        })
    }

    /// The next of it: whole blocks of the cipher, as a database's pages are.
    fn add(&mut self, plain: &[u8]) -> Result<(), String> {
        debug_assert!(plain.len().is_multiple_of(16));
        self.page.clear();
        self.page.extend_from_slice(plain);
        self.stream.apply(&mut self.page)?;
        self.mac.update(&self.page);
        self.out.write_all(&self.page).map_err(unwritten)
    }

    fn finish(mut self) -> Result<(W, Hmac<sha2::Sha256>), String> {
        let tag = self.mac.finalize().into_bytes();
        self.out.write_all(&tag).map_err(unwritten)?;
        self.out.flush().map_err(unwritten)?;
        Ok((self.out, self.blank))
    }
}

fn unwritten(error: impl std::fmt::Display) -> String {
    format!("Couldn't write the backup file: {error}")
}

fn uncopied(error: impl std::fmt::Display) -> String {
    format!("Couldn't copy the message archive: {error}")
}

/// The copy of the archive a backup is written from, beside it. It is
/// encrypted under a key that is known nowhere else, so what a crash leaves of
/// it can't be read; it goes when WinZap starts again.
pub const COPY: &str = "backup.copy";

struct Copy(PathBuf);

impl Drop for Copy {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

/// Writes the archive to `to` as a backup, and says how many messages and
/// chats are in it. It has a connection of its own and sees the archive as it
/// is now, so messages go on coming in meanwhile. Nothing of it is in memory
/// but a few pages, nor on the disk unencrypted, and `to` is there only once
/// all of it is.
pub fn write(archive: &Path, key: &DbKey, to: &Path, password: &str) -> Result<(u64, u64), String> {
    write_with_rounds(archive, key, to, password, DEFAULT_ROUNDS)
}

pub(crate) fn write_with_rounds(
    archive: &Path,
    key: &DbKey,
    to: &Path,
    password: &str,
    rounds: u32,
) -> Result<(u64, u64), String> {
    if password.chars().count() < MIN_PASSWORD_CHARS {
        return Err(format!("Use at least {MIN_PASSWORD_CHARS} characters."));
    }
    if let Some(folder) = to.parent()
        && !folder.as_os_str().is_empty()
    {
        std::fs::create_dir_all(folder)
            .map_err(|e| format!("Couldn't create the backup folder: {e}"))?;
    }
    let partial = to.with_extension("wzbak.new");
    let written = std::fs::File::create(&partial)
        .map_err(unwritten)
        .and_then(|file| write_to(archive, key, file, &partial, password, rounds))
        .and_then(|counted| {
            std::fs::rename(&partial, to)
                .map_err(|e| format!("Couldn't save the backup file: {e}"))?;
            Ok(counted)
        });
    if written.is_err() {
        let _ = std::fs::remove_file(&partial);
        // Windows' window for saving made it, empty, when it was given its name.
        if std::fs::metadata(to).is_ok_and(|file| file.is_file() && file.len() == 0) {
            let _ = std::fs::remove_file(to);
        }
    }
    written
}

fn write_to(
    archive: &Path,
    key: &DbKey,
    file: std::fs::File,
    path: &Path,
    password: &str,
    rounds: u32,
) -> Result<(u64, u64), String> {
    // Let go of after the connection: Windows deletes no file that is open.
    let copy = Copy(archive.with_file_name(COPY));
    let _ = std::fs::remove_file(&copy.0);
    let db = crate::vault::connect(archive, key).map_err(uncopied)?;
    db.execute_batch(&DbKey::random()?.attach(&copy.0, "copy"))
        .map_err(uncopied)?;
    // What is copied is as good as thrown away: it needs no journal.
    db.execute_batch(
        "PRAGMA copy.journal_mode = OFF;
         PRAGMA copy.synchronous = OFF;
         BEGIN;",
    )
    .map_err(uncopied)?;
    // Copied row by row, not page by page: what was deleted may still lie in
    // the archive's empty pages.
    db.query_row("SELECT sqlcipher_export('copy')", [], |_| Ok(()))
        .map_err(uncopied)?;
    let count = |table: &str| {
        db.query_row(&format!("SELECT count(*) FROM copy.{table}"), [], |row| {
            row.get::<_, i64>(0)
        })
        .map(|many| many.max(0) as u64)
        .map_err(uncopied)
    };
    let (messages, chats) = (count("messages")?, count("chats")?);
    db.execute_batch("COMMIT;").map_err(uncopied)?;

    write_pages(&db, file, path, password, rounds)?;
    Ok((messages, chats))
}

/// The copy's pages into a backup file, which is then read again: older
/// backups are deleted for this one.
fn write_pages(
    db: &Connection,
    file: std::fs::File,
    path: &Path,
    password: &str,
    rounds: u32,
) -> Result<(), String> {
    let mut sealer = Sealer::new(std::io::BufWriter::new(file), password, rounds)?;
    let mut pages = db
        .prepare("SELECT data FROM sqlite_dbpage('copy')")
        .map_err(uncopied)?;
    let mut rows = pages.query([]).map_err(uncopied)?;
    let mut first = true;
    while let Some(row) = rows.next().map_err(uncopied)? {
        let page = row
            .get_ref(0)
            .and_then(|data| data.as_blob().map_err(Into::into))
            .map_err(uncopied)?;
        if std::mem::take(&mut first) && !page.starts_with(SQLITE_MAGIC) {
            return Err("Invalid archive snapshot.".to_owned());
        }
        sealer.add(page)?;
    }
    if first {
        return Err("Invalid archive snapshot.".to_owned());
    }
    let (file, mac) = sealer.finish()?;
    let file = file.into_inner().map_err(unwritten)?;
    file.sync_all().map_err(unwritten)?;
    drop(file);
    match reads_back(path, mac) {
        Ok(true) => Ok(()),
        Ok(false) => Err(unwritten("it doesn't read back as it was written")),
        Err(error) => Err(unwritten(error)),
    }
}

/// Whether a backup on the disk is whole. `mac` has its key, and nothing else.
fn reads_back(path: &Path, mut mac: Hmac<sha2::Sha256>) -> std::io::Result<bool> {
    let mut file = std::fs::File::open(path)?;
    let mut left = file.metadata()?.len().saturating_sub(TAG_LEN as u64);
    let mut part = vec![0u8; 256 * 1024];
    while left > 0 {
        let size = part.len().min(usize::try_from(left).unwrap_or(usize::MAX));
        file.read_exact(&mut part[..size])?;
        mac.update(&part[..size]);
        left -= size as u64;
    }
    let mut tag = [0u8; TAG_LEN];
    file.read_exact(&mut tag)?;
    Ok(constant_time_eq(&mac.finalize().into_bytes(), &tag))
}

/// How many of the backups it made by itself WinZap keeps.
const KEPT: usize = 3;

/// Where a backup WinZap makes by itself goes: `wanted`, or beside it when
/// something it didn't make itself has that name.
pub fn place_for(wanted: PathBuf, made: &[String]) -> PathBuf {
    let ours = |path: &Path| made.iter().any(|one| Path::new(one) == path);
    if !wanted.exists() || ours(&wanted) {
        return wanted;
    }
    let name = wanted
        .file_stem()
        .map(|name| name.to_string_lossy().into_owned())
        .unwrap_or_default();
    (2..)
        .map(|number| wanted.with_file_name(format!("{name} ({number}).wzbak")))
        .find(|path| !path.exists() || ours(path))
        .unwrap_or(wanted)
}

/// A new one is there: of those WinZap `made` by itself before it the oldest
/// are deleted, and the ones that stay are told, the oldest first. Nothing
/// else in the folder is touched. After WhatsApp was linked again the list
/// starts anew: that archive may hold less, and must not push out the backups
/// of the fuller one.
pub fn retire(mut made: Vec<String>, new: &Path) -> Vec<String> {
    // One that isn't there (deleted, or on a drive that is away) is not
    // counted, nor looked for again.
    made.retain(|one| Path::new(one) != new && Path::new(one).exists());
    made.push(new.to_string_lossy().into_owned());
    let over = made.len().saturating_sub(KEPT);
    for old in made.drain(..over) {
        if let Err(error) = std::fs::remove_file(&old) {
            log::warn!("an old backup was not deleted: {error}");
        }
    }
    made
}

/// Verifies HMAC and decrypts a v1 or v2 `.wzbak` blob back into plaintext SQLite bytes.
pub fn open(blob: &[u8], password: &str) -> Result<Vec<u8>, String> {
    if password.is_empty() {
        return Err("The backup password can't be empty.".to_owned());
    }
    if blob.len() < HEADER_LEN + SQLITE_MAGIC.len() + TAG_LEN {
        return Err("This file is not a valid WinZap backup.".to_owned());
    }
    if &blob[0..4] != MAGIC {
        return Err("This file is not a valid WinZap backup.".to_owned());
    }
    let version = u32::from_le_bytes(blob[4..8].try_into().unwrap());
    let rounds = u32::from_le_bytes(blob[8..12].try_into().unwrap());
    if !(MIN_ROUNDS..=MAX_ROUNDS).contains(&rounds) {
        return Err("This backup file is damaged.".to_owned());
    }
    let salt = &blob[12..28];
    let nonce: [u8; NONCE_LEN] = blob[28..40].try_into().unwrap();
    let payload_end = blob.len() - TAG_LEN;
    let stored_tag = &blob[payload_end..];

    let (enc_key, mac_key) = match version {
        VERSION_V2 => derive_keys_v2(password, salt, rounds)?,
        VERSION_V1 => derive_keys_v1(password, salt, rounds)?,
        other => return Err(format!("Unsupported backup version ({other}).")),
    };

    let expected_tag = compute_tag(&mac_key.0, &blob[..payload_end])?;
    if !constant_time_eq(&expected_tag, stored_tag) {
        return Err("Wrong backup password or damaged backup file.".to_owned());
    }

    let mut plain = blob[HEADER_LEN..payload_end].to_vec();
    Stream::new(&enc_key.0, nonce)?.apply(&mut plain)?;
    if plain.len() < SQLITE_MAGIC.len() || &plain[..16] != SQLITE_MAGIC {
        return Err("Decrypted backup is not a valid archive database.".to_owned());
    }
    Ok(plain)
}

/// Overwrites a temporary plaintext buffer in memory before releasing it.
pub fn zeroize_vec(buf: &mut Vec<u8>) {
    for byte in buf.iter_mut() {
        // SAFETY: volatile write prevents dead-store elimination.
        unsafe { std::ptr::write_volatile(byte, 0) };
    }
    std::sync::atomic::compiler_fence(std::sync::atomic::Ordering::SeqCst);
    buf.clear();
}

fn mac_with(key: &[u8]) -> Result<Hmac<sha2::Sha256>, String> {
    <Hmac<sha2::Sha256> as KeyInit>::new_from_slice(key)
        .map_err(|_| "MAC initialization failed.".to_owned())
}

fn compute_tag(mac_key: &[u8], data: &[u8]) -> Result<[u8; TAG_LEN], String> {
    let mut mac = mac_with(mac_key)?;
    mac.update(data);
    let bytes = mac.finalize().into_bytes();
    let mut out = [0u8; TAG_LEN];
    out.copy_from_slice(&bytes);
    Ok(out)
}

fn constant_time_eq(a: &[u8], b: &[u8]) -> bool {
    if a.len() != b.len() {
        return false;
    }
    let mut diff = 0u8;
    for (&x, &y) in a.iter().zip(b.iter()) {
        diff |= x ^ y;
    }
    diff == 0
}

/// AES-256-CTR, from its first block on.
struct Stream {
    cipher: Aes256,
    nonce: [u8; NONCE_LEN],
    counter: u32,
}

impl Stream {
    fn new(key: &[u8], nonce: [u8; NONCE_LEN]) -> Result<Self, String> {
        let cipher = <Aes256 as aes::cipher::KeyInit>::new_from_slice(key)
            .map_err(|_| "Cipher initialization failed.".to_owned())?;
        Ok(Self {
            cipher,
            nonce,
            counter: 1,
        })
    }

    /// The next of it encrypted or decrypted. Only the last may end within a
    /// block.
    fn apply(&mut self, data: &mut [u8]) -> Result<(), String> {
        for chunk in data.chunks_mut(16) {
            let mut block = [0u8; 16];
            block[..NONCE_LEN].copy_from_slice(&self.nonce);
            block[NONCE_LEN..].copy_from_slice(&self.counter.to_be_bytes());
            self.cipher.encrypt_block((&mut block).into());
            for (dst, &ks) in chunk.iter_mut().zip(block.iter()) {
                *dst ^= ks;
            }
            self.counter = self
                .counter
                .checked_add(1)
                .ok_or_else(|| "Backup exceeds maximum supported size.".to_owned())?;
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// An archive with one message in a folder of its own, and its key.
    fn archive(name: &str) -> (PathBuf, DbKey, crate::store::Store) {
        let dir = std::env::temp_dir().join(format!("winzap_{name}_{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let key = DbKey::for_tests(11);
        let store = crate::store::Store::open_encrypted(&dir.join("archive.db"), &key).unwrap();
        store
            .add_message(&crate::store::Message {
                id: "one".into(),
                chat: "905551112233@s.whatsapp.net".into(),
                ts: 10,
                kind: "text".into(),
                text: "words to look for".into(),
                ..Default::default()
            })
            .unwrap();
        (dir, key, store)
    }

    #[test]
    fn a_backup_opens_with_its_password_alone_and_whole_alone() {
        let (dir, key, _store) = archive("backup_opens");
        let to = dir.join("folder").join("one.wzbak");
        let write = |password: &str| {
            write_with_rounds(&dir.join("archive.db"), &key, &to, password, MIN_ROUNDS)
        };
        assert!(write("short9999").is_err());
        assert!(!to.exists());
        assert_eq!(write("correct-horse-battery").unwrap(), (1, 0));

        let sealed = std::fs::read(&to).unwrap();
        assert_eq!(&sealed[..4], MAGIC);
        assert_eq!(
            u32::from_le_bytes(sealed[4..8].try_into().unwrap()),
            VERSION_V2
        );
        let opened = open(&sealed, "correct-horse-battery").unwrap();
        assert_eq!(&opened[..16], SQLITE_MAGIC);
        assert!(open(&sealed, "wrong-password").is_err());
        let mut tampered = sealed.clone();
        tampered[HEADER_LEN + 5] ^= 0x01;
        assert!(open(&tampered, "correct-horse-battery").is_err());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn nothing_readable_is_left_of_making_a_backup() {
        let (dir, key, store) = archive("backup_leaves");
        store
            .add_message(&crate::store::Message {
                id: "gone".into(),
                chat: "905551112233@s.whatsapp.net".into(),
                ts: 20,
                kind: "text".into(),
                text: "deleted before the backup".into(),
                ..Default::default()
            })
            .unwrap();
        store
            .delete_message("905551112233@s.whatsapp.net", "gone")
            .unwrap();
        let to = dir.join("one.wzbak");
        write_with_rounds(
            &dir.join("archive.db"),
            &key,
            &to,
            "correct-horse-battery",
            MIN_ROUNDS,
        )
        .unwrap();

        let has = |data: &[u8], words: &[u8]| data.windows(words.len()).any(|part| part == words);
        for file in std::fs::read_dir(&dir).unwrap() {
            let path = file.unwrap().path();
            assert_ne!(path.file_name().unwrap(), COPY);
            assert_ne!(path.extension().unwrap(), "new");
            assert!(!has(&std::fs::read(&path).unwrap(), b"words to look for"));
        }
        // Nor is what was deleted in the backup, for who has its password.
        let opened = open(&std::fs::read(&to).unwrap(), "correct-horse-battery").unwrap();
        assert!(has(&opened, b"words to look for"));
        assert!(!has(&opened, b"deleted before the backup"));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn only_the_oldest_of_its_own_backups_go() {
        let dir = std::env::temp_dir().join(format!("winzap_backup_old_{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let at = |name: &str| dir.join(name).to_string_lossy().into_owned();
        let make = |name: &str| std::fs::write(dir.join(name), name).unwrap();
        // By hand, and by itself before WhatsApp was linked anew.
        make("by hand.wzbak");
        make("WinZap 2026-12-01.wzbak");

        let mut made = Vec::new();
        for day in ["2027-01-01", "2027-01-08", "2027-01-15", "2027-01-22"] {
            let name = format!("WinZap {day}.wzbak");
            make(&name);
            made = retire(made, &dir.join(name));
        }
        assert_eq!(
            made,
            [
                at("WinZap 2027-01-08.wzbak"),
                at("WinZap 2027-01-15.wzbak"),
                at("WinZap 2027-01-22.wzbak"),
            ]
        );
        assert!(!dir.join("WinZap 2027-01-01.wzbak").exists());
        assert!(dir.join("by hand.wzbak").exists());
        assert!(dir.join("WinZap 2026-12-01.wzbak").exists());

        // Two were taken elsewhere: the one left is not one too many.
        std::fs::remove_file(&made[1]).unwrap();
        std::fs::remove_file(&made[2]).unwrap();
        make("WinZap 2027-01-29.wzbak");
        made = retire(made, &dir.join("WinZap 2027-01-29.wzbak"));
        assert_eq!(
            made,
            [at("WinZap 2027-01-08.wzbak"), at("WinZap 2027-01-29.wzbak")]
        );

        // Its own of that day is written anew, another's is not.
        let own = dir.join("WinZap 2027-01-29.wzbak");
        assert_eq!(place_for(own.clone(), &made), own);
        assert_eq!(
            place_for(dir.join("WinZap 2026-12-01.wzbak"), &made),
            dir.join("WinZap 2026-12-01 (2).wzbak")
        );
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn a_backup_that_fails_leaves_no_empty_file() {
        let (dir, _key, _store) = archive("backup_failed");
        let to = dir.join("one.wzbak");
        let fails = || {
            let other = DbKey::for_tests(99);
            let archive = dir.join("archive.db");
            write_with_rounds(&archive, &other, &to, "correct-horse-battery", MIN_ROUNDS)
                .unwrap_err()
        };
        std::fs::write(&to, b"").unwrap();
        fails();
        assert!(!to.exists());
        // One that was there before stays as it was.
        std::fs::write(&to, b"an older backup").unwrap();
        fails();
        assert_eq!(std::fs::read(&to).unwrap(), b"an older backup");
        assert!(!to.with_extension("wzbak.new").exists());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn a_damaged_backup_does_not_read_back() {
        let (dir, key, _store) = archive("backup_damaged");
        let to = dir.join("one.wzbak");
        let archive = dir.join("archive.db");
        write_with_rounds(&archive, &key, &to, "correct-horse-battery", MIN_ROUNDS).unwrap();
        let mut sealed = std::fs::read(&to).unwrap();
        let (_, mac_key) =
            derive_keys_v2("correct-horse-battery", &sealed[12..28], MIN_ROUNDS).unwrap();
        assert!(reads_back(&to, mac_with(&mac_key.0).unwrap()).unwrap());
        let middle = sealed.len() / 2;
        sealed[middle] ^= 0x10;
        std::fs::write(&to, &sealed).unwrap();
        assert!(!reads_back(&to, mac_with(&mac_key.0).unwrap()).unwrap());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn opens_legacy_v1_backups_seamlessly() {
        let mut sample = Vec::from(&SQLITE_MAGIC[..]);
        sample.extend_from_slice(b"legacy v1 backup payload");
        let salt = [7u8; SALT_LEN];
        let nonce = [9u8; NONCE_LEN];
        let (enc_key, mac_key) = derive_keys_v1("oldpass", &salt, MIN_ROUNDS).unwrap();

        let mut v1 = Vec::new();
        v1.extend_from_slice(MAGIC);
        v1.extend_from_slice(&VERSION_V1.to_le_bytes());
        v1.extend_from_slice(&MIN_ROUNDS.to_le_bytes());
        v1.extend_from_slice(&salt);
        v1.extend_from_slice(&nonce);
        let cipher_start = v1.len();
        v1.extend_from_slice(&sample);
        Stream::new(&enc_key.0, nonce)
            .unwrap()
            .apply(&mut v1[cipher_start..])
            .unwrap();
        let tag = compute_tag(&mac_key.0, &v1).unwrap();
        v1.extend_from_slice(&tag);

        let opened = open(&v1, "oldpass").unwrap();
        assert_eq!(opened, sample);
    }
}
