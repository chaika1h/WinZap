//! Files the phone uploads again, once WhatsApp's servers no longer have them.
//!
//! Asked for one, the phone says only where its new copy is. It is meant to be
//! encrypted with the key in the message; it need not be the very file first
//! sent, since the phone may have kept another.
//!
//! Since the end of September 2026 Android's WhatsApp encrypts such copies
//! with a key made for each and tells it to nobody: the answer has no key, nor
//! does anything the phone sends after. Its linked devices download the copy
//! and can't open it (whatsapp-rust's issue 2133, wacli's 462). An iPhone's
//! copies open. So a phone whose copies don't open is remembered, and isn't
//! made to upload for nothing each time a chat with old photos is opened.

use std::path::Path;

use super::*;
use whatsapp_rust::download::{Downloadable, MediaType};

/// When the phone was found to send copies that don't open (seconds).
const SEALS: &str = "phone_seals_copies";
/// That many of them in a row, and no other between.
const ENOUGH: u32 = 3;
/// It is put to the test again after this long: an update of WhatsApp on the
/// phone may have put it right.
const FOR: i64 = 14 * 86_400;

/// What an encrypted file is downloaded by when a hash of it is wanting: its
/// key's MAC tells that it is the message's, but the library wouldn't start
/// without the hash of the encrypted file.
pub(super) struct Unhashed<'a> {
    file: &'a dyn Downloadable,
    /// Nor is it held to the hash of the file itself.
    any: bool,
}

impl<'a> Unhashed<'a> {
    pub(super) fn new(file: &'a dyn Downloadable) -> Self {
        Self { file, any: false }
    }

    /// A sticker our own phone says where to find. It is named by the hash of
    /// the file that was made a favourite, and what the phone uploads for it
    /// can be another (its WebP written anew): the same picture, under the
    /// key the phone told. From anybody else that would let one sticker be
    /// put in another's place.
    pub(super) fn from_our_phone(file: &'a dyn Downloadable) -> Self {
        Self { file, any: true }
    }

    pub(super) fn needed(file: &dyn Downloadable) -> bool {
        file.is_encrypted() && file.file_enc_sha256().is_none()
    }
}

impl Downloadable for Unhashed<'_> {
    fn direct_path(&self) -> Option<&str> {
        self.file.direct_path()
    }
    fn media_key(&self) -> Option<&[u8]> {
        self.file.media_key()
    }
    fn file_enc_sha256(&self) -> Option<&[u8]> {
        self.file.file_enc_sha256()
    }
    fn file_sha256(&self) -> Option<&[u8]> {
        self.file.file_sha256().filter(|_| !self.any)
    }
    fn file_length(&self) -> Option<u64> {
        self.file.file_length()
    }
    fn app_info(&self) -> MediaType {
        self.file.app_info()
    }
    fn requires_encrypted_hash(&self) -> bool {
        false
    }
}

/// Whether the phone's copy came, but not under the message's key. Each of
/// the servers is tried for it, and a longer file reaches the most that is
/// taken before the last of them.
pub(super) fn sealed_anew(error: &str) -> bool {
    error.contains("invalid MAC") || error.contains("byte budget exceeded")
}

/// Whether the phone's copy is byte for byte the file first sent. Only then
/// does the message point at it from now on: whoever it is forwarded to
/// checks the hashes it was sent with.
pub(super) async fn as_first_sent(kind: &str, media: &[u8], path: &str) -> bool {
    let Some(first) = media::file_hash(kind, media) else {
        return false;
    };
    let path = path.to_owned();
    tokio::task::spawn_blocking(move || hash_of(Path::new(&path)).is_ok_and(|hash| hash == first))
        .await
        .unwrap_or(false)
}

pub(super) fn hash_of(path: &Path) -> std::io::Result<Vec<u8>> {
    use sha2::Digest as _;
    use std::io::Read as _;
    let mut file = std::fs::File::open(path)?;
    let mut hash = sha2::Sha256::new();
    let mut part = vec![0; 64 * 1024];
    loop {
        match file.read(&mut part)? {
            0 => return Ok(hash.finalize().to_vec()),
            read => hash.update(&part[..read]),
        }
    }
}

impl Engine {
    /// Whether the phone's copies are known not to open here.
    pub(super) fn phone_seals_copies(&self) -> bool {
        self.store
            .meta(SEALS)
            .and_then(|at| at.parse::<i64>().ok())
            .is_some_and(|at| (0..FOR).contains(&now().saturating_sub(at)))
    }

    /// What came of asking the phone for a file; `opened`, its copy is here.
    pub(super) fn phone_answered(&mut self, answer: PhoneAnswer, opened: bool) {
        match answer {
            PhoneAnswer::Sealed => {
                self.sealed_copies = self.sealed_copies.saturating_add(1);
                if self.sealed_copies >= ENOUGH && !self.phone_seals_copies() {
                    log::info!("the phone's copies don't open here: not asked for by itself");
                    let _ = self.store.set_meta(SEALS, &now().to_string());
                    self.sealed_copies = 0;
                }
            }
            PhoneAnswer::Sent if opened => {
                self.sealed_copies = 0;
                if self.phone_seals_copies() {
                    let _ = self.store.set_meta(SEALS, "0");
                }
            }
            _ => {}
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use whatsapp_rust::wacore::download::{DownloadUtils, MediaHost};

    fn photo() -> wa::message::ImageMessage {
        let mut photo = wa::message::ImageMessage::default();
        photo.file_sha256 = Some(vec![1; 32]);
        photo.file_enc_sha256 = Some(vec![2; 32]);
        photo.media_key = Some(vec![3; 32]);
        photo.direct_path = Some("/v/t62/again.enc?oh=1&oe=2".into());
        photo
    }

    /// The library turns away an encrypted file without its hash before it
    /// asks for anything, unless told that it isn't needed.
    #[test]
    fn the_phones_copy_can_be_asked_for_without_a_hash() {
        let hosts = [MediaHost::new("mmg.example.com")];
        let photo = photo();
        assert!(!Unhashed::needed(&photo));
        let bare = without_hashes("image", &photo.encode_to_vec()).unwrap();
        let bare = wa::message::ImageMessage::decode_from_slice(&bare).unwrap();
        assert!(Unhashed::needed(&bare));
        assert!(DownloadUtils::prepare_download_requests_with_hosts(&bare, &hosts).is_err());
        let asked =
            DownloadUtils::prepare_download_requests_with_hosts(&Unhashed::new(&bare), &hosts)
                .unwrap();
        assert_eq!(
            asked[0].url,
            "https://mmg.example.com/v/t62/again.enc?oh=1&oe=2"
        );
        // A picture that was never encrypted is held to its hash as before.
        let mut open = photo;
        (open.media_key, open.file_enc_sha256) = (None, None);
        assert!(!Unhashed::needed(&open));
    }

    /// The encrypted file is checked as ever, the picture in it isn't held to
    /// the name it goes by.
    #[test]
    fn our_phones_sticker_need_not_be_the_file_it_is_named_by() {
        let hosts = [MediaHost::new("mmg.example.com")];
        let mut sticker = wa::message::StickerMessage::default();
        sticker.file_sha256 = Some(vec![1; 32]);
        sticker.file_enc_sha256 = Some(vec![2; 32]);
        sticker.media_key = Some(vec![3; 32]);
        sticker.direct_path = Some("/v/t62/again.enc?oh=1".into());
        let told = Unhashed::from_our_phone(&sticker);
        assert!(told.file_sha256().is_none());
        assert_eq!(told.file_enc_sha256(), Some(&[2; 32][..]));
        let as_ever = DownloadUtils::prepare_download_requests_with_hosts(&sticker, &hosts);
        let asked = DownloadUtils::prepare_download_requests_with_hosts(&told, &hosts);
        assert_eq!(asked.unwrap()[0].url, as_ever.unwrap()[0].url);
    }

    #[tokio::test]
    async fn only_the_file_first_sent_takes_the_messages_place() {
        use sha2::Digest as _;
        let path = std::env::temp_dir().join(format!("winzap-copy-{}", std::process::id()));
        std::fs::write(&path, b"the phone's copy").unwrap();
        let place = path.to_string_lossy().into_owned();
        let mut photo = photo();
        assert!(!as_first_sent("image", &photo.encode_to_vec(), &place).await);
        photo.file_sha256 = Some(sha2::Sha256::digest(b"the phone's copy").to_vec());
        assert!(as_first_sent("image", &photo.encode_to_vec(), &place).await);
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn a_phone_whose_copies_dont_open_isnt_asked_by_itself() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let emit = Emitter::new(|_| {});
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        for _ in 0..2 {
            engine.phone_answered(PhoneAnswer::Sealed, false);
        }
        // One that did open: those before were something else.
        engine.phone_answered(PhoneAnswer::Sent, true);
        for _ in 0..2 {
            engine.phone_answered(PhoneAnswer::Sealed, false);
        }
        // It has no such file, or doesn't answer: says nothing of its copies.
        engine.phone_answered(PhoneAnswer::Refused, false);
        assert!(!engine.phone_seals_copies());
        engine.phone_answered(PhoneAnswer::Sealed, false);
        assert!(engine.phone_seals_copies());
        // Asked for by a click, one opened: asked by itself again.
        engine.phone_answered(PhoneAnswer::Sent, true);
        assert!(!engine.phone_seals_copies());
        // Two weeks on it is tried anew, and another round of sealed copies
        // suppresses auto-requests again even without an intervening success.
        let old = now() - FOR - 1;
        engine.store.set_meta(SEALS, &old.to_string()).unwrap();
        assert!(!engine.phone_seals_copies());
        for _ in 0..ENOUGH {
            engine.phone_answered(PhoneAnswer::Sealed, false);
        }
        assert!(engine.phone_seals_copies());
        engine.store.set_meta(SEALS, &old.to_string()).unwrap();
        assert!(!engine.phone_seals_copies());
        for _ in 0..ENOUGH {
            engine.phone_answered(PhoneAnswer::Sealed, false);
        }
        assert!(engine.phone_seals_copies());
    }
}
