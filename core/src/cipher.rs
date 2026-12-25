//! SQLCipher's crypto, in Rust (`SQLCIPHER_CRYPTO_CUSTOM`).
//!
//! The archive and the session are SQLCipher databases (see `vault`). SQLCipher
//! asks a "provider" for its primitives: AES-256-CBC for the pages, HMAC (SHA-1,
//! SHA-256 or SHA-512) to authenticate them, PBKDF2 to derive keys, and random
//! bytes for salts and IVs. Its own providers wrap OpenSSL; this one gives it
//! the RustCrypto implementations the WhatsApp library already builds (AES with
//! the CPU's AES instructions when it has them), so no OpenSSL is needed
//! anywhere. libsqlite3-sys is built to call `winzap_sqlcipher_setup` (see
//! vendor/libsqlite3-sys/WINZAP.md). The databases stay in SQLCipher 4's own
//! format, readable by any SQLCipher given the key.

use std::ffi::{c_char, c_int, c_void};

use aes::Aes256;
use aes::cipher::{BlockCipherDecrypt, BlockCipherEncrypt};
use hmac::{Hmac, KeyInit, Mac};

const SQLITE_OK: c_int = 0;
const SQLITE_ERROR: c_int = 1;
const ENCRYPT: c_int = 1;

const HMAC_SHA1: c_int = 0;
const HMAC_SHA256: c_int = 1;
const HMAC_SHA512: c_int = 2;

const KEY_SIZE: usize = 32;
const BLOCK: usize = 16;

/// SQLCipher's `sqlcipher_provider`, field for field.
#[repr(C)]
pub struct Provider {
    init: Option<unsafe extern "C" fn() -> c_int>,
    shutdown: Option<unsafe extern "C" fn()>,
    get_provider_name: Option<unsafe extern "C" fn(*mut c_void) -> *const c_char>,
    add_random: Option<unsafe extern "C" fn(*mut c_void, *const c_void, c_int) -> c_int>,
    random: Option<unsafe extern "C" fn(*mut c_void, *mut c_void, c_int) -> c_int>,
    #[allow(clippy::type_complexity)]
    hmac: Option<
        unsafe extern "C" fn(
            *mut c_void,
            c_int,
            *const u8,
            c_int,
            *const u8,
            c_int,
            *const u8,
            c_int,
            *mut u8,
        ) -> c_int,
    >,
    #[allow(clippy::type_complexity)]
    kdf: Option<
        unsafe extern "C" fn(
            *mut c_void,
            c_int,
            *const u8,
            c_int,
            *const u8,
            c_int,
            c_int,
            c_int,
            *mut u8,
        ) -> c_int,
    >,
    #[allow(clippy::type_complexity)]
    cipher: Option<
        unsafe extern "C" fn(
            *mut c_void,
            c_int,
            *const u8,
            c_int,
            *const u8,
            *const u8,
            c_int,
            *mut u8,
        ) -> c_int,
    >,
    get_cipher: Option<unsafe extern "C" fn(*mut c_void) -> *const c_char>,
    get_key_sz: Option<unsafe extern "C" fn(*mut c_void) -> c_int>,
    get_iv_sz: Option<unsafe extern "C" fn(*mut c_void) -> c_int>,
    get_block_sz: Option<unsafe extern "C" fn(*mut c_void) -> c_int>,
    get_hmac_sz: Option<unsafe extern "C" fn(*mut c_void, c_int) -> c_int>,
    ctx_init: Option<unsafe extern "C" fn(*mut *mut c_void) -> c_int>,
    ctx_free: Option<unsafe extern "C" fn(*mut *mut c_void) -> c_int>,
    fips_status: Option<unsafe extern "C" fn(*mut c_void) -> c_int>,
    get_provider_version: Option<unsafe extern "C" fn(*mut c_void) -> *const c_char>,
    /// SQLCipher's own: its list of providers. Left as it is.
    next: *mut Provider,
}

/// Called by SQLCipher as SQLite starts: fills in the provider it made.
///
/// # Safety
/// `provider` is SQLCipher's, allocated for a `sqlcipher_provider`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn winzap_sqlcipher_setup(provider: *mut Provider) -> c_int {
    // SAFETY: SQLCipher's own provider, as the caller promises.
    let Some(provider) = (unsafe { provider.as_mut() }) else {
        return SQLITE_ERROR;
    };
    provider.init = Some(init);
    provider.shutdown = Some(shutdown);
    provider.get_provider_name = Some(provider_name);
    provider.add_random = Some(add_random);
    provider.random = Some(random);
    provider.hmac = Some(hmac);
    provider.kdf = Some(kdf);
    provider.cipher = Some(cipher);
    provider.get_cipher = Some(cipher_name);
    provider.get_key_sz = Some(key_size);
    provider.get_iv_sz = Some(block_size);
    provider.get_block_sz = Some(block_size);
    provider.get_hmac_sz = Some(hmac_size);
    provider.ctx_init = Some(ctx_init);
    provider.ctx_free = Some(ctx_free);
    provider.fips_status = Some(fips_status);
    provider.get_provider_version = Some(provider_version);
    SQLITE_OK
}

unsafe extern "C" fn init() -> c_int {
    SQLITE_OK
}

unsafe extern "C" fn shutdown() {}

unsafe extern "C" fn provider_name(_: *mut c_void) -> *const c_char {
    c"winzap-rustcrypto".as_ptr()
}

unsafe extern "C" fn provider_version(_: *mut c_void) -> *const c_char {
    c"1".as_ptr()
}

unsafe extern "C" fn cipher_name(_: *mut c_void) -> *const c_char {
    c"aes-256-cbc".as_ptr()
}

unsafe extern "C" fn key_size(_: *mut c_void) -> c_int {
    KEY_SIZE as c_int
}

unsafe extern "C" fn block_size(_: *mut c_void) -> c_int {
    BLOCK as c_int
}

unsafe extern "C" fn hmac_size(_: *mut c_void, algorithm: c_int) -> c_int {
    match algorithm {
        HMAC_SHA1 => 20,
        HMAC_SHA256 => 32,
        HMAC_SHA512 => 64,
        _ => 0,
    }
}

/// No state to keep: every call stands alone.
unsafe extern "C" fn ctx_init(ctx: *mut *mut c_void) -> c_int {
    if !ctx.is_null() {
        // SAFETY: SQLCipher's slot for the context.
        unsafe { *ctx = std::ptr::null_mut() };
    }
    SQLITE_OK
}

unsafe extern "C" fn ctx_free(_: *mut *mut c_void) -> c_int {
    SQLITE_OK
}

unsafe extern "C" fn fips_status(_: *mut c_void) -> c_int {
    0
}

/// The system's generator needs no seeding.
unsafe extern "C" fn add_random(_: *mut c_void, _: *const c_void, _: c_int) -> c_int {
    SQLITE_OK
}

unsafe extern "C" fn random(_: *mut c_void, buffer: *mut c_void, length: c_int) -> c_int {
    let Ok(length) = usize::try_from(length) else {
        return SQLITE_ERROR;
    };
    if length == 0 {
        return SQLITE_OK;
    }
    if buffer.is_null() {
        return SQLITE_ERROR;
    }
    // SAFETY: SQLCipher's buffer of `length` bytes.
    let out = unsafe { std::slice::from_raw_parts_mut(buffer.cast::<u8>(), length) };
    if getrandom::fill(out).is_ok() {
        SQLITE_OK
    } else {
        SQLITE_ERROR
    }
}

/// A buffer SQLCipher passed, as a slice (empty for none).
///
/// # Safety
/// `data` points to `length` readable bytes, or `length` is 0.
unsafe fn bytes<'a>(data: *const u8, length: c_int) -> Option<&'a [u8]> {
    let length = usize::try_from(length).ok()?;
    if length == 0 {
        return Some(&[]);
    }
    if data.is_null() {
        return None;
    }
    // SAFETY: as the caller promises.
    Some(unsafe { std::slice::from_raw_parts(data, length) })
}

/// The HMAC of `in` then `in2` (when there is one).
unsafe extern "C" fn hmac(
    _: *mut c_void,
    algorithm: c_int,
    key: *const u8,
    key_size: c_int,
    data: *const u8,
    data_size: c_int,
    more: *const u8,
    more_size: c_int,
    out: *mut u8,
) -> c_int {
    // SAFETY: SQLCipher's buffers, of the sizes it gives.
    let (Some(key), Some(data)) = (unsafe { bytes(key, key_size) }, unsafe {
        bytes(data, data_size)
    }) else {
        return SQLITE_ERROR;
    };
    let more = if more.is_null() {
        Some(&[][..])
    } else {
        // SAFETY: as above.
        unsafe { bytes(more, more_size) }
    };
    let Some(more) = more else {
        return SQLITE_ERROR;
    };
    let digest = match algorithm {
        HMAC_SHA1 => mac::<Hmac<sha1::Sha1>>(key, &[data, more]),
        HMAC_SHA256 => mac::<Hmac<sha2::Sha256>>(key, &[data, more]),
        HMAC_SHA512 => mac::<Hmac<sha2::Sha512>>(key, &[data, more]),
        _ => None,
    };
    let Some(digest) = digest else {
        return SQLITE_ERROR;
    };
    if out.is_null() {
        return SQLITE_ERROR;
    }
    // SAFETY: room for the algorithm's digest (`hmac_size`), as SQLCipher sizes it.
    unsafe { std::ptr::copy_nonoverlapping(digest.as_ptr(), out, digest.len()) };
    SQLITE_OK
}

fn mac<M: Mac + KeyInit>(key: &[u8], parts: &[&[u8]]) -> Option<Vec<u8>> {
    let mut mac = <M as KeyInit>::new_from_slice(key).ok()?;
    for part in parts {
        mac.update(part);
    }
    Some(mac.finalize().into_bytes().to_vec())
}

/// PBKDF2 with the HMAC asked for.
unsafe extern "C" fn kdf(
    _: *mut c_void,
    algorithm: c_int,
    pass: *const u8,
    pass_size: c_int,
    salt: *const u8,
    salt_size: c_int,
    rounds: c_int,
    key_size: c_int,
    key: *mut u8,
) -> c_int {
    // SAFETY: SQLCipher's buffers, of the sizes it gives.
    let (Some(pass), Some(salt)) = (unsafe { bytes(pass, pass_size) }, unsafe {
        bytes(salt, salt_size)
    }) else {
        return SQLITE_ERROR;
    };
    let (Ok(rounds), Ok(size)) = (u32::try_from(rounds), usize::try_from(key_size)) else {
        return SQLITE_ERROR;
    };
    if key.is_null() || rounds == 0 {
        return SQLITE_ERROR;
    }
    // SAFETY: SQLCipher's key buffer of `key_size` bytes.
    let out = unsafe { std::slice::from_raw_parts_mut(key, size) };
    let done = match algorithm {
        HMAC_SHA1 => pbkdf2::<Hmac<sha1::Sha1>>(pass, salt, rounds, out),
        HMAC_SHA256 => pbkdf2::<Hmac<sha2::Sha256>>(pass, salt, rounds, out),
        HMAC_SHA512 => pbkdf2::<Hmac<sha2::Sha512>>(pass, salt, rounds, out),
        _ => false,
    };
    if done { SQLITE_OK } else { SQLITE_ERROR }
}

/// RFC 8018's PBKDF2: block i is U1 ^ … ^ Uc, U1 = PRF(salt ‖ i), Uj = PRF(Uj-1).
pub(crate) fn pbkdf2<M: Mac + KeyInit + Clone>(
    pass: &[u8],
    salt: &[u8],
    rounds: u32,
    out: &mut [u8],
) -> bool {
    let Ok(prf) = <M as KeyInit>::new_from_slice(pass) else {
        return false;
    };
    let size = <M as hmac::digest::OutputSizeUser>::output_size();
    for (index, chunk) in out.chunks_mut(size).enumerate() {
        let Ok(number) = u32::try_from(index + 1) else {
            return false;
        };
        let mut first = prf.clone();
        first.update(salt);
        first.update(&number.to_be_bytes());
        let mut u = first.finalize().into_bytes();
        let mut block = u.clone();
        for _ in 1..rounds {
            let mut next = prf.clone();
            next.update(&u);
            u = next.finalize().into_bytes();
            for (into, from) in block.iter_mut().zip(u.iter()) {
                *into ^= from;
            }
        }
        chunk.copy_from_slice(&block[..chunk.len()]);
    }
    true
}

/// AES-256 in CBC mode, no padding (a page is whole blocks): `in` to `out`,
/// block by block, so the two may even be the same buffer.
unsafe extern "C" fn cipher(
    _: *mut c_void,
    mode: c_int,
    key: *const u8,
    key_size: c_int,
    iv: *const u8,
    data: *const u8,
    data_size: c_int,
    out: *mut u8,
) -> c_int {
    // SAFETY: SQLCipher's key and IV, of the sizes this provider gave it.
    let (Some(key), Some(iv)) = (unsafe { bytes(key, key_size) }, unsafe {
        bytes(iv, BLOCK as c_int)
    }) else {
        return SQLITE_ERROR;
    };
    let Ok(size) = usize::try_from(data_size) else {
        return SQLITE_ERROR;
    };
    if size % BLOCK != 0 || (size > 0 && (data.is_null() || out.is_null())) {
        return SQLITE_ERROR;
    }
    let Ok(aes) = Aes256::new_from_slice(key) else {
        return SQLITE_ERROR;
    };
    let mut chain = [0u8; BLOCK];
    chain.copy_from_slice(iv);
    let mut block = aes::Block::default();
    for at in (0..size).step_by(BLOCK) {
        let mut input = [0u8; BLOCK];
        // SAFETY: block `at` of SQLCipher's `data_size` bytes, read before
        // the same block of `out` is written.
        unsafe { std::ptr::copy_nonoverlapping(data.add(at), input.as_mut_ptr(), BLOCK) };
        if mode == ENCRYPT {
            for (into, (a, b)) in block.iter_mut().zip(input.iter().zip(chain.iter())) {
                *into = a ^ b;
            }
            aes.encrypt_block(&mut block);
            chain.copy_from_slice(&block);
        } else {
            block.copy_from_slice(&input);
            aes.decrypt_block(&mut block);
            for (into, from) in block.iter_mut().zip(chain.iter()) {
                *into ^= from;
            }
            chain = input;
        }
        // SAFETY: block `at` of SQLCipher's output buffer, as large as `data`.
        unsafe { std::ptr::copy_nonoverlapping(block.as_ptr(), out.add(at), BLOCK) };
    }
    SQLITE_OK
}

#[cfg(test)]
mod tests {
    use super::*;

    fn hex(bytes: &[u8]) -> String {
        bytes.iter().map(|byte| format!("{byte:02x}")).collect()
    }

    #[test]
    fn pbkdf2_gives_the_published_test_vectors() {
        // RFC 6070's (HMAC-SHA1), and the usual SHA-256 one.
        let mut out = [0u8; 20];
        assert!(pbkdf2::<Hmac<sha1::Sha1>>(
            b"password",
            b"salt",
            2,
            &mut out
        ));
        assert_eq!(hex(&out), "ea6c014dc72d6f8ccd1ed92ace1d41f0d8de8957");
        let mut out = [0u8; 32];
        assert!(pbkdf2::<Hmac<sha2::Sha256>>(
            b"password",
            b"salt",
            1,
            &mut out
        ));
        assert_eq!(
            hex(&out),
            "120fb6cffcf8b32c43e7225256c4f837a86548c92ccc35480805987cb70be17b"
        );
    }

    fn from_hex(text: &str) -> Vec<u8> {
        (0..text.len() / 2)
            .map(|i| u8::from_str_radix(&text[i * 2..i * 2 + 2], 16).unwrap())
            .collect()
    }

    #[test]
    fn aes_cbc_gives_the_nist_vector_and_comes_back() {
        // NIST SP 800-38A F.2.5, CBC-AES256.Encrypt, all four blocks (exercises CBC chaining).
        let key = from_hex("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4");
        let iv = from_hex("000102030405060708090a0b0c0d0e0f");
        let plain = from_hex(
            "6bc1bee22e409f96e93d7e117393172a\
             ae2d8a571e03ac9c9eb76fac45af8e51\
             30c81c46a35ce411e5fbc1191a0a52ef\
             f69f2445df4f9b17ad2b417be66c3710",
        );
        let expected = "\
            f58c4c04d6e5f1ba779eabfb5f7bfbd6\
            9cfc4e967edb808d679f777bc6702c7d\
            39f23369a9d9bacfa530e26304231461\
            b2eb05e2c39be9fcda6c19078c6a9d1b";
        let mut out = vec![0u8; plain.len()];
        // SAFETY: buffers of the sizes given.
        let rc = unsafe {
            cipher(
                std::ptr::null_mut(),
                ENCRYPT,
                key.as_ptr(),
                32,
                iv.as_ptr(),
                plain.as_ptr(),
                plain.len() as c_int,
                out.as_mut_ptr(),
            )
        };
        assert_eq!(rc, SQLITE_OK);
        assert_eq!(hex(&out), expected);
        let mut back = vec![0u8; plain.len()];
        // SAFETY: as above.
        let rc = unsafe {
            cipher(
                std::ptr::null_mut(),
                0,
                key.as_ptr(),
                32,
                iv.as_ptr(),
                out.as_ptr(),
                out.len() as c_int,
                back.as_mut_ptr(),
            )
        };
        assert_eq!(rc, SQLITE_OK);
        assert_eq!(back, plain);
        // In-place encrypt and decrypt (SQLCipher reuses one buffer for both).
        let mut inplace = plain.clone();
        // SAFETY: `inplace` has 64 readable and writable bytes.
        let rc = unsafe {
            cipher(
                std::ptr::null_mut(),
                ENCRYPT,
                key.as_ptr(),
                32,
                iv.as_ptr(),
                inplace.as_ptr(),
                inplace.len() as c_int,
                inplace.as_mut_ptr(),
            )
        };
        assert_eq!(rc, SQLITE_OK);
        assert_eq!(hex(&inplace), expected);
        // SAFETY: as above.
        let rc = unsafe {
            cipher(
                std::ptr::null_mut(),
                0,
                key.as_ptr(),
                32,
                iv.as_ptr(),
                inplace.as_ptr(),
                inplace.len() as c_int,
                inplace.as_mut_ptr(),
            )
        };
        assert_eq!(rc, SQLITE_OK);
        assert_eq!(inplace, plain);
    }
}
