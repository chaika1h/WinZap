//! Downloading photos, videos, audio and documents, with retries, and
//! asking the phone to upload again what WhatsApp's servers no longer have.

use super::*;

/// Thumbnail pixel budget for sticker picker tiles (sharp up to 200% DPI).
pub(super) const STICKER_THUMB_SIDE: u32 = 160;

/// Turns a 32-byte SHA-256 into 64 lowercase hex characters (a safe filename).
pub(super) fn sticker_hash_hex(bytes: &[u8]) -> Option<String> {
    if bytes.len() != 32 {
        return None;
    }
    let mut out = String::with_capacity(64);
    for b in bytes {
        use std::fmt::Write as _;
        let _ = write!(out, "{b:02x}");
    }
    Some(out)
}

/// Decodes a base64-encoded 32-byte sticker SHA-256 into 64 hex chars.
pub(super) fn sticker_hash_base64_to_hex(hash_b64: &str) -> Option<String> {
    use base64::Engine as _;
    let bytes = base64::engine::general_purpose::STANDARD
        .decode(hash_b64.trim())
        .ok()?;
    sticker_hash_hex(&bytes)
}

/// The 32 bytes of a sticker's base64 hash.
pub(super) fn hash_bytes(hash_b64: &str) -> Option<Vec<u8>> {
    use base64::Engine as _;
    base64::engine::general_purpose::STANDARD
        .decode(hash_b64.trim())
        .ok()
        .filter(|hash| hash.len() == 32)
}

/// Extracts the base64 SHA-256 hash from an encoded `StickerMessage` protobuf.
pub(super) fn sticker_hash_from_media(media: &[u8]) -> Option<String> {
    use base64::Engine as _;
    let sticker = wa::message::StickerMessage::decode_from_slice(media).ok()?;
    let sha = sticker.file_sha256.filter(|b| b.len() == 32)?;
    Some(base64::engine::general_purpose::STANDARD.encode(sha))
}

pub(super) fn sticker_cache_path(data_dir: &std::path::Path, hex: &str) -> std::path::PathBuf {
    data_dir.join("stickers").join(format!("{hex}.webp"))
}

/// A sound sticker's sound: WhatsApp's newer stickers carry a short clip,
/// played when the sticker is tapped.
pub(super) fn sticker_sound(
    sticker: &wa::message::StickerMessage,
) -> Option<&wa::message::AudioMessage> {
    match sticker.audio.as_ref()? {
        wa::message::sticker_message::Audio::AudioMessage(audio) => Some(audio),
        #[allow(unreachable_patterns)]
        _ => None,
    }
}

/// How long a sticker's sound is, in whole seconds (at least one), or 0 for
/// a silent sticker. Kept as the sticker's length, so the app knows it has
/// one without the sticker as it came.
pub(super) fn sticker_sound_seconds(sticker: &wa::message::StickerMessage) -> u32 {
    sticker_sound(sticker).map_or(0, |audio| audio.seconds.unwrap_or(0).max(1))
}

/// Where a sticker's sound is kept: beside the stickers, by the sound's own
/// hash, so the same sticker sent in many chats is downloaded once.
pub(super) fn sticker_sound_path(
    data_dir: &std::path::Path,
    audio: &wa::message::AudioMessage,
    chat: &str,
    id: &str,
) -> std::path::PathBuf {
    let extension = audio_extension(audio.mimetype.as_deref());
    match audio.file_sha256.as_deref().and_then(sticker_hash_hex) {
        Some(hex) => data_dir
            .join("stickers")
            .join("sounds")
            .join(format!("{hex}.{extension}")),
        None => data_dir
            .join("media")
            .join(format!("{}-sound.{extension}", file_stem(chat, id))),
    }
}

/// How much of a file is taken: the size it was sent with is only what its
/// sender says. Three times that (a host may fail midway, and another starts
/// over), and one that doesn't say is taken for a small one. More, and the
/// download stops.
fn limits(said: Option<u64>) -> DownloadLimits {
    const LEAST: u64 = 4 * 1024 * 1024;
    let most = said
        .filter(|said| *said > 0)
        .unwrap_or(MEDIA_MAX_BYTES)
        .saturating_mul(3)
        .max(LEAST);
    // On its way it is a little longer (padding, a MAC).
    DownloadLimits::new(most.saturating_add(4096), most)
}

/// A photo or sticker that would take gigabytes to show isn't kept, nor one
/// of a kind that can't be told; only stickers may be a Lottie ZIP.
fn check_shape(bytes: &[u8], allow_lottie: bool) -> Result<(), String> {
    if (allow_lottie && bytes.starts_with(b"PK\x03\x04"))
        || crate::shape::known_and_bearable(bytes, crate::shape::MOST_PIXELS)
    {
        Ok(())
    } else {
        Err("the picture has too many pixels, or isn't one".to_owned())
    }
}

/// Downloads and decrypts a sticker's sound to `target`.
pub(super) async fn download_sticker_sound(
    client: &Client,
    audio: &wa::message::AudioMessage,
    target: &std::path::Path,
) -> Result<(), String> {
    check_size(audio.file_length, MEDIA_MAX_BYTES)?;
    let bytes = client
        .download(audio, limits(audio.file_length))
        .await
        .map_err(|error| download_failed(&error))?;
    if bytes.is_empty() {
        return Err("the sound came empty".to_owned());
    }
    write_atomic(target, &bytes).map_err(|error| error.to_string())?;
    mark_from_internet(target);
    Ok(())
}

/// A message as it is sent: a sound sticker goes inside the wrapper
/// WhatsApp sends them in, which apps that can't play the sound open to the
/// sticker it holds. Done last, once the sticker has its reply, timer or
/// forwarded mark, which go on the sticker itself.
pub(super) fn wrap_sound_sticker(mut message: wa::Message) -> wa::Message {
    use whatsapp_rust::waproto::protobuf::MessageField;
    if !message
        .sticker_message
        .as_option()
        .is_some_and(|sticker| sticker_sound(sticker).is_some())
    {
        return message;
    }
    let mut inner = wa::Message::default();
    inner.sticker_message = std::mem::replace(&mut message.sticker_message, MessageField::none());
    let mut wrapper = wa::message::FutureProofMessage::default();
    wrapper.message = MessageField::some(inner);
    message.audio_sticker_message = MessageField::some(wrapper);
    message
}

pub(super) fn sticker_thumb_path(data_dir: &std::path::Path, hex: &str) -> std::path::PathBuf {
    data_dir
        .join("stickers")
        .join("small")
        .join(format!("{hex}.webp"))
}

/// The small pictures as they were made before: a sticker's first frame,
/// whatever was on it. Made again (see `anim::make_thumbnail`), and the old
/// ones done away with. Once, in the background.
pub(super) fn remake_sticker_thumbs(data_dir: &std::path::Path) {
    let old = data_dir.join("stickers").join("thumbs");
    let Ok(files) = std::fs::read_dir(&old) else {
        return;
    };
    for file in files.flatten() {
        let name = file.file_name();
        if let Some(hex) = name.to_str().and_then(|name| name.strip_suffix(".webp")) {
            let _ =
                ensure_sticker_thumb_from_file(data_dir, &sticker_cache_path(data_dir, hex), hex);
        }
    }
    let _ = std::fs::remove_dir_all(&old);
}

/// Writes `bytes` to `target` via a sibling temp file so concurrent readers
/// never see a partially written image.
fn write_atomic(target: &std::path::Path, bytes: &[u8]) -> std::io::Result<()> {
    use std::sync::atomic::{AtomicU64, Ordering};
    static SEQ: AtomicU64 = AtomicU64::new(0);
    if let Some(parent) = target.parent() {
        std::fs::create_dir_all(parent)?;
    }
    let n = SEQ.fetch_add(1, Ordering::Relaxed);
    let tmp = target.with_extension(format!("tmp.{}.{n}", std::process::id()));
    std::fs::write(&tmp, bytes)?;
    if std::fs::rename(&tmp, target).is_err() {
        // Another worker may have raced and written the exact same content-addressed file.
        let _ = std::fs::remove_file(&tmp);
        if !target.is_file() {
            std::fs::write(target, bytes)?;
        }
    }
    Ok(())
}

/// Ensures a small static WebP thumbnail exists for `hex` from already-loaded
/// sticker bytes, returning its path if available.
pub(super) fn ensure_sticker_thumb_from_bytes(
    data_dir: &std::path::Path,
    hex: &str,
    bytes: &[u8],
) -> Option<String> {
    let thumb = sticker_thumb_path(data_dir, hex);
    if thumb.is_file() {
        return Some(thumb.to_string_lossy().into_owned());
    }
    let small = crate::anim::make_thumbnail(bytes, STICKER_THUMB_SIDE)?;
    write_atomic(&thumb, &small).ok()?;
    Some(thumb.to_string_lossy().into_owned())
}

/// Ensures a small static WebP thumbnail exists for `hex` by reading an
/// already-downloaded sticker file on disk.
pub(super) fn ensure_sticker_thumb_from_file(
    data_dir: &std::path::Path,
    source: &std::path::Path,
    hex: &str,
) -> Option<String> {
    let thumb = sticker_thumb_path(data_dir, hex);
    if thumb.is_file() {
        return Some(thumb.to_string_lossy().into_owned());
    }
    let meta = std::fs::metadata(source).ok()?;
    if !meta.is_file() || meta.len() > 16 * 1024 * 1024 {
        return None;
    }
    let bytes = std::fs::read(source).ok()?;
    ensure_sticker_thumb_from_bytes(data_dir, hex, &bytes)
}

/// Throttled download progress reporter wired into [`ProgressWriter`].
#[derive(Clone)]
pub(super) struct DownloadProgress {
    pub inputs: mpsc::UnboundedSender<Input>,
    pub chat: String,
    pub id: String,
}

/// Wraps any [`whatsapp_rust::wacore::download::DownloadWriter`] and reports
/// throttled 0–99% progress back to the engine loop as decrypted bytes arrive.
struct ProgressWriter<W> {
    inner: W,
    written: u64,
    total: u64,
    last_percent: Option<u8>,
    last_sent: Option<Instant>,
    progress: Option<DownloadProgress>,
}

impl<W> ProgressWriter<W> {
    fn new(inner: W, total: Option<u64>, progress: Option<DownloadProgress>) -> Self {
        Self {
            inner,
            written: 0,
            total: total.unwrap_or(0),
            last_percent: None,
            last_sent: None,
            progress,
        }
    }

    fn report(&mut self) {
        let Some(ref target) = self.progress else {
            return;
        };
        if self.total == 0 {
            return;
        }
        let percent = self
            .written
            .saturating_mul(99)
            .checked_div(self.total)
            .unwrap_or(0)
            .min(99) as u8;
        let now = Instant::now();
        let should_send = match (self.last_percent, self.last_sent) {
            (None, _) => true,
            (Some(prev), Some(at)) => {
                percent >= prev.saturating_add(4)
                    || (percent != prev && now.duration_since(at) >= Duration::from_millis(120))
            }
            (Some(prev), None) => percent != prev,
        };
        if should_send {
            self.last_percent = Some(percent);
            self.last_sent = Some(now);
            let _ = target.inputs.send(Input::Downloading {
                chat: target.chat.clone(),
                id: target.id.clone(),
                percent,
            });
        }
    }

    fn into_inner(self) -> W {
        self.inner
    }
}

impl<W: std::io::Write> std::io::Write for ProgressWriter<W> {
    fn write(&mut self, buf: &[u8]) -> std::io::Result<usize> {
        let n = self.inner.write(buf)?;
        self.written = self.written.saturating_add(n as u64);
        self.report();
        Ok(n)
    }

    fn flush(&mut self) -> std::io::Result<()> {
        self.inner.flush()
    }
}

impl<W: std::io::Seek> std::io::Seek for ProgressWriter<W> {
    fn seek(&mut self, pos: std::io::SeekFrom) -> std::io::Result<u64> {
        let at = self.inner.seek(pos)?;
        self.written = at;
        Ok(at)
    }
}

impl<W: whatsapp_rust::wacore::download::DownloadWriter>
    whatsapp_rust::wacore::download::DownloadWriter for ProgressWriter<W>
{
    fn truncate(&mut self, len: u64) -> std::io::Result<()> {
        self.inner.truncate(len)?;
        self.written = self.written.min(len);
        if len == 0 {
            self.last_percent = None;
        }
        Ok(())
    }
}

async fn download_to_vec(
    client: &Client,
    downloadable: &dyn whatsapp_rust::download::Downloadable,
    said_len: Option<u64>,
    progress: Option<DownloadProgress>,
) -> Result<Vec<u8>, String> {
    // Untrusted peer metadata: cap initial capacity so a spoofed file_length
    // cannot force a large upfront allocation before bytes arrive.
    const MAX_PREALLOC: u64 = 2 * 1024 * 1024;
    let initial = said_len
        .filter(|&n| n > 0)
        .map(|n| n.min(MAX_PREALLOC) as usize)
        .unwrap_or(0);
    let writer = ProgressWriter::new(
        std::io::Cursor::new(Vec::with_capacity(initial)),
        said_len,
        progress,
    );
    let unhashed = Unhashed::new(downloadable);
    let downloadable = if Unhashed::needed(downloadable) {
        &unhashed
    } else {
        downloadable
    };
    let finished = client
        .download_to_writer(downloadable, writer, limits(said_len))
        .await
        .map_err(|error| download_failed(&error))?;
    Ok(finished.into_inner().into_inner())
}

async fn download_to_file(
    client: &Client,
    downloadable: &dyn whatsapp_rust::download::Downloadable,
    said_len: Option<u64>,
    target: &std::path::Path,
    progress: Option<DownloadProgress>,
) -> Result<String, String> {
    use std::io::Write as _;
    use std::sync::atomic::{AtomicU64, Ordering};
    static SEQ: AtomicU64 = AtomicU64::new(0);
    fn failed(error: impl std::fmt::Display) -> String {
        error.to_string()
    }
    if let Some(parent) = target.parent() {
        std::fs::create_dir_all(parent).map_err(failed)?;
    }
    let n = SEQ.fetch_add(1, Ordering::Relaxed);
    let mut tmp_os = target.as_os_str().to_owned();
    tmp_os.push(format!(".tmp.{}.{n}", std::process::id()));
    let tmp = std::path::PathBuf::from(tmp_os);
    let file = std::fs::OpenOptions::new()
        .create(true)
        .truncate(true)
        .read(true)
        .write(true)
        .open(&tmp)
        .map_err(failed)?;
    let writer = ProgressWriter::new(
        std::io::BufWriter::with_capacity(64 * 1024, file),
        said_len,
        progress,
    );
    let unhashed = Unhashed::new(downloadable);
    let downloadable = if Unhashed::needed(downloadable) {
        &unhashed
    } else {
        downloadable
    };
    match client
        .download_to_writer(downloadable, writer, limits(said_len))
        .await
    {
        Ok(mut finished) => {
            let flushed = finished.flush();
            // Close the file handle before removing or renaming (required on Windows).
            drop(finished);
            if let Err(error) = flushed {
                let _ = std::fs::remove_file(&tmp);
                return Err(error.to_string());
            }
            if let Err(error) = std::fs::rename(&tmp, target) {
                let _ = std::fs::remove_file(target);
                if let Err(retry_err) = std::fs::rename(&tmp, target) {
                    let _ = std::fs::remove_file(&tmp);
                    return Err(format!("{error}; {retry_err}"));
                }
            }
            mark_from_internet(target);
            Ok(target.to_string_lossy().into_owned())
        }
        Err(error) => {
            let _ = std::fs::remove_file(&tmp);
            Err(download_failed(&error))
        }
    }
}

/// Downloads and decrypts media into `data_dir` (`stickers/` by hash for
/// stickers, `media/` for everything else), returning the file's path.
pub(super) async fn download_picture(
    client: &Client,
    kind: &str,
    media: &[u8],
    data_dir: &std::path::Path,
    chat: &str,
    id: &str,
    progress: Option<DownloadProgress>,
) -> Result<String, String> {
    fn failed(error: impl std::fmt::Display) -> String {
        error.to_string()
    }
    if kind == "sticker" {
        let sticker = wa::message::StickerMessage::decode_from_slice(media).map_err(failed)?;
        check_size(sticker.file_length, MEDIA_MAX_BYTES)?;
        if let Some(hex) = sticker.file_sha256.as_deref().and_then(sticker_hash_hex) {
            let target = sticker_cache_path(data_dir, &hex);
            if target.is_file() {
                let _ = ensure_sticker_thumb_from_file(data_dir, &target, &hex);
                return Ok(target.to_string_lossy().into_owned());
            }
            let told = Unhashed::from_our_phone(&sticker);
            let file: &dyn whatsapp_rust::download::Downloadable =
                if chat == crate::store::STICKER_FILES {
                    &told
                } else {
                    &sticker
                };
            let bytes = download_to_vec(client, file, sticker.file_length, progress).await?;
            check_shape(&bytes, true)?;
            write_atomic(&target, &bytes).map_err(failed)?;
            mark_from_internet(&target);
            let _ = ensure_sticker_thumb_from_bytes(data_dir, &hex, &bytes);
            return Ok(target.to_string_lossy().into_owned());
        }
        let bytes = download_to_vec(client, &sticker, sticker.file_length, progress).await?;
        check_shape(&bytes, true)?;
        let folder = data_dir.join("media");
        std::fs::create_dir_all(&folder).map_err(failed)?;
        let path = folder.join(format!("{}.webp", file_stem(chat, id)));
        std::fs::write(&path, bytes).map_err(failed)?;
        mark_from_internet(&path);
        return Ok(path.to_string_lossy().into_owned());
    }
    let folder = data_dir.join("media");
    match kind {
        "image" => {
            let image = wa::message::ImageMessage::decode_from_slice(media).map_err(failed)?;
            check_size(image.file_length, MEDIA_MAX_BYTES)?;
            let extension = match image.mimetype.as_deref() {
                Some("image/png") => "png",
                Some("image/webp") => "webp",
                Some("image/gif") => "gif",
                _ => "jpg",
            };
            let bytes = download_to_vec(client, &image, image.file_length, progress).await?;
            check_shape(&bytes, false)?;
            std::fs::create_dir_all(&folder).map_err(failed)?;
            let path = folder.join(format!("{}.{extension}", file_stem(chat, id)));
            write_atomic(&path, &bytes).map_err(failed)?;
            mark_from_internet(&path);
            Ok(path.to_string_lossy().into_owned())
        }
        "video" | "ptv" => {
            let video = wa::message::VideoMessage::decode_from_slice(media).map_err(failed)?;
            check_size(video.file_length, FILE_MAX_BYTES)?;
            let extension = match video.mimetype.as_deref() {
                Some("video/quicktime") => "mov",
                Some("video/3gpp") => "3gp",
                Some("video/webm") => "webm",
                _ => "mp4",
            };
            let path = folder.join(format!("{}.{extension}", file_stem(chat, id)));
            download_to_file(client, &video, video.file_length, &path, progress).await
        }
        "audio" => {
            let audio = wa::message::AudioMessage::decode_from_slice(media).map_err(failed)?;
            check_size(audio.file_length, FILE_MAX_BYTES)?;
            let extension = audio_extension(audio.mimetype.as_deref());
            let path = folder.join(format!("{}.{extension}", file_stem(chat, id)));
            download_to_file(client, &audio, audio.file_length, &path, progress).await
        }
        "document" => {
            let document =
                wa::message::DocumentMessage::decode_from_slice(media).map_err(failed)?;
            check_size(document.file_length, FILE_MAX_BYTES)?;
            // The name it was sent with, after the message's own prefix so
            // two files of the same name do not overwrite each other.
            let name = document
                .file_name
                .as_deref()
                .or(document.title.as_deref())
                .unwrap_or("document");
            let path = folder.join(format!("{}_{}", file_stem(chat, id), safe_file_name(name)));
            download_to_file(client, &document, document.file_length, &path, progress).await
        }
        other => Err(format!("nothing to download in a {other} message")),
    }
}

/// Marks a file as come from the internet (Windows' Mark of the Web), as
/// browsers mark what they download: Windows then checks it before it runs
/// (SmartScreen), and Office opens it in Protected View.
pub(super) fn mark_from_internet(path: &std::path::Path) {
    #[cfg(windows)]
    {
        let mut stream = path.as_os_str().to_owned();
        stream.push(":Zone.Identifier");
        if let Err(error) = std::fs::write(&stream, "[ZoneTransfer]\r\nZoneId=3\r\n") {
            log::warn!("not marked as from the internet: {error}");
        }
    }
    #[cfg(not(windows))]
    let _ = path;
}

/// A download error, with which check the file failed when it came but
/// didn't verify (its key's MAC, or the hash of the encrypted or decrypted
/// file): the library's own text only says that one did.
fn download_failed(error: &(dyn std::error::Error + 'static)) -> String {
    use whatsapp_rust::wacore::download::MediaDecryptionError;
    let mut text = error.to_string();
    let mut cause = error.source();
    while let Some(inner) = cause {
        if let Some(why) = inner.downcast_ref::<MediaDecryptionError>() {
            text.push_str(&format!(" ({why})"));
            break;
        }
        cause = inner.source();
    }
    text
}

/// The media message without the hashes of the file first sent. A file the
/// phone uploaded again can differ from that one (it kept another copy),
/// while still being encrypted with the message's key, which the download
/// checks all the same. A sticker is kept by its hash, and has to be the same.
pub(super) fn without_hashes(kind: &str, media: &[u8]) -> Option<Vec<u8>> {
    macro_rules! bare {
        ($kind:ty) => {{
            let mut media = <$kind>::decode_from_slice(media).ok()?;
            media.file_enc_sha256 = None;
            media.file_sha256 = None;
            Some(media.encode_to_vec())
        }};
    }
    match kind {
        "image" => bare!(wa::message::ImageMessage),
        "sticker" => {
            let mut sticker = wa::message::StickerMessage::decode_from_slice(media).ok()?;
            sticker.file_enc_sha256 = None;
            Some(sticker.encode_to_vec())
        }
        "video" | "ptv" => bare!(wa::message::VideoMessage),
        "audio" => bare!(wa::message::AudioMessage),
        "document" => bare!(wa::message::DocumentMessage),
        _ => None,
    }
}

/// The hash of the file a media message was sent with.
pub(super) fn file_hash(kind: &str, media: &[u8]) -> Option<Vec<u8>> {
    macro_rules! hash {
        ($kind:ty) => {
            <$kind>::decode_from_slice(media).ok()?.file_sha256
        };
    }
    match kind {
        "image" => hash!(wa::message::ImageMessage),
        "sticker" => hash!(wa::message::StickerMessage),
        "video" | "ptv" => hash!(wa::message::VideoMessage),
        "audio" => hash!(wa::message::AudioMessage),
        "document" => hash!(wa::message::DocumentMessage),
        _ => None,
    }
}

/// The file type for an audio message: WhatsApp's voice messages are Ogg Opus.
pub(super) fn audio_extension(mimetype: Option<&str>) -> &'static str {
    match mimetype.map(|kind| kind.split(';').next().unwrap_or("").trim()) {
        Some("audio/mpeg") => "mp3",
        Some("audio/mp4" | "audio/x-m4a" | "audio/aac") => "m4a",
        Some("audio/wav" | "audio/x-wav") => "wav",
        _ => "ogg",
    }
}

/// A file name Windows accepts: no path separators or reserved characters,
/// not too long. Nor the marks that turn text around (a sender's
/// "photo\u{202E}gpj.exe" shows as "photoexe.jpg"): they go. Nor spaces and
/// dots at its end, which Windows drops as it writes the file: what is asked
/// about "photo.exe. ." would then not be asked about the "photo.exe" it is.
pub(super) fn safe_file_name(name: &str) -> String {
    let cleaned: String = name
        .chars()
        .filter(|c| !matches!(c, '\u{061C}' | '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}' | '\u{2066}'..='\u{2069}'))
        .map(|c| match c {
            '<' | '>' | ':' | '"' | '/' | '\\' | '|' | '?' | '*' => '_',
            c if c.is_control() => '_',
            c => c,
        })
        .collect();
    let at_end = |c: char| c.is_whitespace() || c == '.';
    let cleaned = cleaned.trim_start().trim_end_matches(at_end).to_owned();
    let cleaned = if cleaned.is_empty() {
        "file".to_owned()
    } else {
        cleaned
    };
    if cleaned.chars().count() <= 120 {
        return cleaned;
    }
    // Preserve the file extension (e.g. ".pdf", ".docx") when truncating long names.
    if let Some((stem, ext)) = cleaned.rsplit_once('.')
        && !stem.is_empty()
        && !ext.is_empty()
        && ext.chars().count() <= 16
        && ext.chars().all(|c| c.is_ascii_alphanumeric())
    {
        let keep_stem = 120usize.saturating_sub(ext.len() + 1);
        let head: String = stem.chars().take(keep_stem).collect();
        let head = head.trim_end_matches(at_end);
        if !head.is_empty() {
            return format!("{head}.{ext}");
        }
    }
    let cut: String = cleaned.chars().take(120).collect();
    let cut = cut.trim_end_matches(at_end);
    if cut.is_empty() {
        "file".to_owned()
    } else {
        cut.to_owned()
    }
}

/// Who sent a message, as the phone needs it to find the message again.
pub(super) struct Origin {
    pub(super) chat: Jid,
    pub(super) sender: Option<Jid>,
    pub(super) from_me: bool,
}

/// What the phone said when asked to upload a file again.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum PhoneAnswer {
    /// Not asked: nothing to ask with (no key, no sender), or a sticker
    /// fetched ahead, which never waits on the phone.
    NotAsked,
    /// It uploaded it again.
    Sent,
    /// It uploaded it again under a key it doesn't tell (phone_copies.rs).
    Sealed,
    /// Not asked, since it is known to do that.
    WouldSeal,
    /// It can't: it no longer has the file.
    Refused,
    /// No answer: it is offline, or we are.
    Silent,
}

/// Asks the phone to upload an expired picture again; the media message
/// with its new download path, or what the phone said instead.
pub(super) async fn reupload(
    client: &Client,
    kind: &str,
    media: &[u8],
    id: &str,
    origin: &Origin,
) -> Result<Vec<u8>, PhoneAnswer> {
    use whatsapp_rust::{MediaRetryResult, MediaReuploadRequest};
    fn not_asked<E>(_: E) -> PhoneAnswer {
        PhoneAnswer::NotAsked
    }
    let key: Option<Vec<u8>> = match kind {
        "image" => {
            wa::message::ImageMessage::decode_from_slice(media)
                .map_err(not_asked)?
                .media_key
        }
        "sticker" => {
            wa::message::StickerMessage::decode_from_slice(media)
                .map_err(not_asked)?
                .media_key
        }
        "video" | "ptv" => {
            wa::message::VideoMessage::decode_from_slice(media)
                .map_err(not_asked)?
                .media_key
        }
        "audio" => {
            wa::message::AudioMessage::decode_from_slice(media)
                .map_err(not_asked)?
                .media_key
        }
        "document" => {
            wa::message::DocumentMessage::decode_from_slice(media)
                .map_err(not_asked)?
                .media_key
        }
        _ => None,
    };
    let key = key.ok_or(PhoneAnswer::NotAsked)?;
    let key = <&[u8; 32]>::try_from(key.as_slice()).map_err(not_asked)?;
    let target = whatsapp_rust::MessageRef::new(
        &origin.chat,
        whatsapp_rust::MessageId::new(id).map_err(not_asked)?,
        origin.sender.as_ref(),
        origin.from_me,
    )
    .map_err(not_asked)?;
    let request = MediaReuploadRequest {
        target,
        media_key: key,
    };
    let direct_path = match client.media_reupload().request(&request).await {
        Ok(MediaRetryResult::Success { direct_path, .. }) => direct_path,
        Ok(other) => {
            log::info!("the phone could not upload a picture again: {other:?}");
            return Err(PhoneAnswer::Refused);
        }
        Err(error) => {
            log::info!("picture re-upload not granted: {error}");
            return Err(PhoneAnswer::Silent);
        }
    };
    // The same message, pointing at the new upload.
    macro_rules! moved {
        ($kind:ty) => {{
            let mut media = <$kind>::decode_from_slice(media).map_err(not_asked)?;
            media.direct_path = Some(direct_path);
            media.url = None;
            Ok(media.encode_to_vec())
        }};
    }
    match kind {
        "image" => moved!(wa::message::ImageMessage),
        "sticker" => moved!(wa::message::StickerMessage),
        "video" | "ptv" => moved!(wa::message::VideoMessage),
        "audio" => moved!(wa::message::AudioMessage),
        _ => moved!(wa::message::DocumentMessage),
    }
}

/// Why a file didn't come, as the app words it, from the first download's
/// error, what the phone said, and the last download's error:
/// - `too_large`: larger than we take;
/// - `offline`: no connection, or the server failed: a later try can bring it;
/// - `phone`: gone from WhatsApp's servers, and the phone didn't answer:
///   it can send it again once it is online;
/// - `sealed`: gone from the servers, and what the phone sends in its place
///   can't be opened here: it is to be seen on the phone;
/// - `gone`: gone from the servers, and the phone no longer has it (or
///   couldn't be asked): only its sender can send it again.
pub(super) fn why_not(first: &str, phone: PhoneAnswer, last: &str) -> &'static str {
    if too_large(first) || too_large(last) {
        return "too_large";
    }
    if !gone_for_good(first) {
        return "offline";
    }
    match phone {
        PhoneAnswer::Silent => "phone",
        PhoneAnswer::Sealed | PhoneAnswer::WouldSeal => "sealed",
        PhoneAnswer::Sent if !gone_for_good(last) => "offline",
        _ => "gone",
    }
}

pub(super) fn too_large(error: &str) -> bool {
    let error = error.to_ascii_lowercase();
    error.contains("larger than") || error.contains("too large")
}

/// A download error no retry fixes: the file is gone from WhatsApp's servers
/// (the phone can upload it again), or it is larger than we take.
pub(super) fn gone_for_good(error: &str) -> bool {
    let error = error.to_ascii_lowercase();
    [
        "403",
        "404",
        "410",
        "not found",
        "gone",
        "cdn rejected",
        "media_validation: true",
        "larger than",
        "too large",
        "nothing to download",
    ]
    .iter()
    .any(|sign| error.contains(sign))
}

pub(super) fn check_size(length: Option<u64>, limit: u64) -> Result<(), String> {
    match length {
        Some(length) if length > limit => Err(format!("{length} bytes is too large")),
        _ => Ok(()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use whatsapp_rust::download::{ClientDownloadError, DownloadCause};
    use whatsapp_rust::wacore::download::MediaDecryptionError;
    use whatsapp_rust::wacore::error::BoxedErrorSource;

    /// As the library returns it: every host failed, the last one on a
    /// check of the file, held as the error's source (its own text leaves
    /// causes out).
    fn hosts_failed(why: MediaDecryptionError) -> ClientDownloadError {
        ClientDownloadError::HostsUnreachable(BoxedErrorSource::new(DownloadCause::Decryption(why)))
    }

    /// Windows drops spaces and dots from a name's end: they would hide the
    /// kind of file it is from whoever looks at the name first.
    #[test]
    fn a_name_ends_as_windows_would_write_it() {
        for name in [
            "bill.exe. .",
            "bill.exe . . .",
            "bill.exe.",
            "bill.exe \u{A0}.",
        ] {
            assert_eq!(safe_file_name(name), "bill.exe", "{name:?}");
        }
        assert_eq!(safe_file_name("bill\u{061C}\u{202E}fdp.exe"), "billfdp.exe");
        assert_eq!(safe_file_name("bill.pdf:run.exe"), "bill.pdf_run.exe");
        assert_eq!(safe_file_name(". . ."), "file");
        let long = safe_file_name(&format!("{} .exe-is-long-as-a-kind", "a".repeat(119)));
        assert_eq!(long, "a".repeat(119));
    }

    #[test]
    fn a_download_error_says_which_check_failed() {
        let text = download_failed(&hosts_failed(MediaDecryptionError::EncryptedSha256Mismatch));
        assert!(text.starts_with("every media host failed"), "{text}");
        assert!(
            text.ends_with(" (SHA-256 mismatch for encrypted media bytes)"),
            "{text}"
        );
        let text = download_failed(&hosts_failed(MediaDecryptionError::InvalidMac));
        assert!(text.ends_with(" (invalid MAC signature)"), "{text}");
        assert!(phone_copies::sealed_anew(&text));
    }

    #[test]
    fn a_message_without_hashes_keeps_its_key_and_place() {
        let mut image = wa::message::ImageMessage::default();
        image.file_sha256 = Some(vec![1; 32]);
        image.file_enc_sha256 = Some(vec![2; 32]);
        image.media_key = Some(vec![3; 32]);
        image.direct_path = Some("/v/t62/new".into());
        let bare = without_hashes("image", &image.encode_to_vec()).unwrap();
        let bare = wa::message::ImageMessage::decode_from_slice(&bare).unwrap();
        assert!(bare.file_sha256.is_none() && bare.file_enc_sha256.is_none());
        assert_eq!(bare.media_key, image.media_key);
        assert_eq!(bare.direct_path, image.direct_path);
    }

    #[test]
    fn safe_file_name_preserves_extension_on_long_names() {
        let long_name = format!("{}.pdf", "a".repeat(160));
        let safe = safe_file_name(&long_name);
        assert!(safe.chars().count() <= 120, "got len {}", safe.len());
        assert!(safe.ends_with(".pdf"), "lost extension: {safe}");
    }

    #[test]
    fn a_failed_download_says_why() {
        let gone = "download failed: 404 Not Found";
        let dropped = "connection reset by peer";
        // Gone from the server: the phone's answer says the rest.
        assert_eq!(why_not(gone, PhoneAnswer::Refused, gone), "gone");
        assert_eq!(why_not(gone, PhoneAnswer::NotAsked, gone), "gone");
        assert_eq!(why_not(gone, PhoneAnswer::Silent, gone), "phone");
        // Sent again, but its download dropped: tried again later.
        assert_eq!(why_not(gone, PhoneAnswer::Sent, dropped), "offline");
        assert_eq!(why_not(gone, PhoneAnswer::Sent, gone), "gone");
        // Its copy doesn't open here, or wouldn't.
        assert_eq!(why_not(gone, PhoneAnswer::Sealed, dropped), "sealed");
        assert_eq!(why_not(gone, PhoneAnswer::WouldSeal, gone), "sealed");
        // No connection: whatever the phone said.
        assert_eq!(why_not(dropped, PhoneAnswer::Silent, dropped), "offline");
        assert_eq!(why_not(dropped, PhoneAnswer::Refused, dropped), "offline");
        assert_eq!(
            why_not("5000000000 bytes is too large", PhoneAnswer::NotAsked, ""),
            "too_large"
        );
    }

    #[test]
    fn progress_writer_throttles_and_resets_on_failover() {
        use std::io::{Cursor, Seek, SeekFrom, Write};
        use whatsapp_rust::wacore::download::DownloadWriter;

        let (tx, mut rx) = mpsc::unbounded_channel();
        let progress = Some(DownloadProgress {
            inputs: tx,
            chat: "905551112233@s.whatsapp.net".to_owned(),
            id: "m1".to_owned(),
        });
        let mut writer = ProgressWriter::new(Cursor::new(Vec::<u8>::new()), Some(1000), progress);

        // First write always reports immediately; small increments under 4% are throttled.
        writer.write_all(&[0u8; 10]).unwrap(); // 0%
        writer.write_all(&[0u8; 20]).unwrap(); // 2% (throttled)
        writer.write_all(&[0u8; 30]).unwrap(); // 5% (emits)
        writer.write_all(&[0u8; 940]).unwrap(); // capped at 99%

        let mut percents = Vec::new();
        while let Ok(Input::Downloading { chat, id, percent }) = rx.try_recv() {
            assert_eq!(chat, "905551112233@s.whatsapp.net");
            assert_eq!(id, "m1");
            percents.push(percent);
        }
        assert_eq!(percents, vec![0, 5, 99]);

        // Host failover truncates to 0 and seeks to start: progress restarts cleanly.
        writer.truncate(0).unwrap();
        writer.seek(SeekFrom::Start(0)).unwrap();
        writer.write_all(&[1u8; 500]).unwrap();
        let restarted = match rx.try_recv().unwrap() {
            Input::Downloading { percent, .. } => percent,
            other => panic!(
                "expected Downloading, got {:?}",
                std::mem::discriminant(&other)
            ),
        };
        assert_eq!(restarted, 49);

        // Unknown file length emits no progress events instead of dividing by zero.
        let (tx2, mut rx2) = mpsc::unbounded_channel();
        let mut unknown = ProgressWriter::new(
            Cursor::new(Vec::<u8>::new()),
            None,
            Some(DownloadProgress {
                inputs: tx2,
                chat: "905551112233@s.whatsapp.net".to_owned(),
                id: "m2".to_owned(),
            }),
        );
        unknown.write_all(&[2u8; 128]).unwrap();
        assert!(rx2.try_recv().is_err());
    }

    #[test]
    fn images_refuse_zip_payloads_and_long_dot_names_stay_non_empty() {
        assert!(check_shape(b"PK\x03\x04lottie", true).is_ok());
        assert!(check_shape(b"PK\x03\x04not-an-image", false).is_err());
        let dotted = format!("{}a", ".".repeat(125));
        assert_eq!(safe_file_name(&dotted), "file");
    }
}
