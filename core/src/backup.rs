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

use aes::Aes256;
use aes::cipher::BlockCipherEncrypt;
use hmac::{Hmac, KeyInit, Mac};

use crate::cipher::pbkdf2;

const MAGIC: &[u8; 4] = b"WZBK";
const VERSION_V1: u32 = 1;
const VERSION_V2: u32 = 2;
const DEFAULT_ROUNDS: u32 = 600_000;
const MIN_ROUNDS: u32 = 10_000;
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

/// Encrypts a plaintext SQLite snapshot into a portable v2 `.wzbak` blob.
pub fn seal(plaintext: &[u8], password: &str) -> Result<Vec<u8>, String> {
    if password.chars().count() < MIN_PASSWORD_CHARS {
        return Err(format!("Use at least {MIN_PASSWORD_CHARS} characters."));
    }
    seal_with_rounds(plaintext, password, DEFAULT_ROUNDS)
}

fn seal_with_rounds(plaintext: &[u8], password: &str, rounds: u32) -> Result<Vec<u8>, String> {
    if plaintext.len() < SQLITE_MAGIC.len() || &plaintext[..16] != SQLITE_MAGIC {
        return Err("Invalid archive snapshot.".to_owned());
    }
    let mut salt = [0u8; SALT_LEN];
    let mut nonce = [0u8; NONCE_LEN];
    getrandom::fill(&mut salt).map_err(|e| format!("Random generator failed: {e}"))?;
    getrandom::fill(&mut nonce).map_err(|e| format!("Random generator failed: {e}"))?;

    let (enc_key, mac_key) = derive_keys_v2(password, &salt, rounds)?;

    let mut out = Vec::with_capacity(HEADER_LEN + plaintext.len() + TAG_LEN);
    out.extend_from_slice(MAGIC);
    out.extend_from_slice(&VERSION_V2.to_le_bytes());
    out.extend_from_slice(&rounds.to_le_bytes());
    out.extend_from_slice(&salt);
    out.extend_from_slice(&nonce);

    let cipher_start = out.len();
    out.extend_from_slice(plaintext);
    ctr_xor(&enc_key.0, &nonce, &mut out[cipher_start..])?;

    let tag = compute_tag(&mac_key.0, &out)?;
    out.extend_from_slice(&tag);
    Ok(out)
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
    ctr_xor(&enc_key.0, &nonce, &mut plain)?;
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

fn compute_tag(mac_key: &[u8], data: &[u8]) -> Result<[u8; TAG_LEN], String> {
    let mut mac = <Hmac<sha2::Sha256> as KeyInit>::new_from_slice(mac_key)
        .map_err(|_| "MAC initialization failed.".to_owned())?;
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

fn ctr_xor(key: &[u8], nonce: &[u8; NONCE_LEN], data: &mut [u8]) -> Result<(), String> {
    let cipher = <Aes256 as aes::cipher::KeyInit>::new_from_slice(key)
        .map_err(|_| "Cipher initialization failed.".to_owned())?;
    let mut counter: u32 = 1;
    for chunk in data.chunks_mut(16) {
        let mut block = [0u8; 16];
        block[..NONCE_LEN].copy_from_slice(nonce);
        block[NONCE_LEN..].copy_from_slice(&counter.to_be_bytes());
        cipher.encrypt_block((&mut block).into());
        for (dst, &ks) in chunk.iter_mut().zip(block.iter()) {
            *dst ^= ks;
        }
        counter = counter
            .checked_add(1)
            .ok_or_else(|| "Backup exceeds maximum supported size.".to_owned())?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn seal_and_open_roundtrip_and_rejects_wrong_password_or_tampering() {
        let mut sample = Vec::from(&SQLITE_MAGIC[..]);
        sample.extend_from_slice(b"mock sqlite payload with arbitrary length 1234567890");

        // Passwords under 10 characters are refused on seal.
        assert!(seal(&sample, "short9999").is_err());

        // Fast round count for unit testing; production `seal` uses DEFAULT_ROUNDS (600,000).
        let sealed = seal_with_rounds(&sample, "correct-horse-battery", MIN_ROUNDS).unwrap();
        assert_eq!(&sealed[..4], MAGIC);
        assert_eq!(
            u32::from_le_bytes(sealed[4..8].try_into().unwrap()),
            VERSION_V2
        );
        assert_ne!(&sealed[HEADER_LEN..HEADER_LEN + 16], SQLITE_MAGIC);

        let opened = open(&sealed, "correct-horse-battery").unwrap();
        assert_eq!(opened, sample);

        // Wrong password fails cleanly before decrypting.
        assert!(open(&sealed, "wrong-password").is_err());

        // Flipping any ciphertext byte fails MAC verification.
        let mut tampered = sealed.clone();
        tampered[HEADER_LEN + 5] ^= 0x01;
        assert!(open(&tampered, "correct-horse-battery").is_err());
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
        ctr_xor(&enc_key.0, &nonce, &mut v1[cipher_start..]).unwrap();
        let tag = compute_tag(&mac_key.0, &v1).unwrap();
        v1.extend_from_slice(&tag);

        let opened = open(&v1, "oldpass").unwrap();
        assert_eq!(opened, sample);
    }
}
