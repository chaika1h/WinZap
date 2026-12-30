//! WinZap's WhatsApp engine.
//!
//! One background thread owns the WhatsApp connection (through
//! `whatsapp-rust`) and the chat archive. The interface talks to it with
//! JSON: commands in through [`wz_command`], events out through the callback
//! given to [`wz_start`].
//!
//! Events (`type` field): `status`, `qr`, `me`, `chats`, `messages`,
//! `message`, `error`. Commands (`cmd` field): `get_chats`, `get_messages`,
//! `send_text`, `mark_read`, `logout`.

mod anim;
mod backup;
mod camera;
mod chain;
mod cipher;
mod engine;
mod h264;
mod iban;
mod picture;
mod shape;
mod store;
mod things;
mod upright;
mod vault;

use std::ffi::{CStr, c_char};
use std::path::PathBuf;
use std::sync::Mutex;

use tokio::sync::mpsc;

/// Receives one event as UTF-8 JSON. The bytes are only valid during the
/// call, which happens on the engine's thread, never on the caller's.
pub type EventCallback = extern "C" fn(json: *const u8, len: usize);

static COMMANDS: Mutex<Option<mpsc::UnboundedSender<engine::Command>>> = Mutex::new(None);

/// Writes every panic, with where it happened, to `engine-crash.log` in the
/// data folder and tells the interface, so a bug shows up as an error to
/// report instead of a silent failure.
fn log_panics(dir: PathBuf, emit: engine::Emitter) {
    std::panic::set_hook(Box::new(move |info| {
        let place = info
            .location()
            .map(|place| format!("{}:{}", place.file(), place.line()))
            .unwrap_or_default();
        let message = info
            .payload()
            .downcast_ref::<&str>()
            .map(|text| (*text).to_owned())
            .or_else(|| info.payload().downcast_ref::<String>().cloned())
            .unwrap_or_else(|| "unknown".to_owned());
        let backtrace = std::backtrace::Backtrace::force_capture();
        let clean_message = without_ids(&message);
        let raw_entry = format!(
            "{:?} panic at {place}: {clean_message}\n{backtrace}\n\n",
            std::time::SystemTime::now()
        );
        let entry = without_ids(&raw_entry);
        if let Ok(mut log) = BoundedLog::open(&dir, "engine-crash", LOG_LIMIT) {
            log.write(&entry);
        }
        emit.error(&format!(
            "WinZap hit a bug ({clean_message} at {place}). Details are in engine-crash.log."
        ));
    }));
}

/// Starts the engine. `data_dir` is a UTF-8, NUL-terminated folder path where
/// the session and the archive are kept. Returns 0, or a negative number when
/// the arguments are unusable or the engine already runs.
///
/// # Safety
/// `data_dir` must point to a NUL-terminated string and `callback` must stay
/// callable until the process exits.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn wz_start(data_dir: *const c_char, callback: EventCallback) -> i32 {
    if data_dir.is_null() {
        return -1;
    }
    let Ok(dir) = unsafe { CStr::from_ptr(data_dir) }.to_str() else {
        return -1;
    };
    let dir = PathBuf::from(dir);
    let mut commands = COMMANDS.lock().unwrap_or_else(|poison| poison.into_inner());
    if commands.is_some() {
        return -2;
    }
    let (sender, receiver) = mpsc::unbounded_channel();
    let emit = engine::Emitter::new(move |json: &str| callback(json.as_ptr(), json.len()));
    log_panics(dir.clone(), emit.clone());
    FileLog::install(&dir);
    let spawned = std::thread::Builder::new()
        .name("winzap-engine".into())
        .spawn(move || {
            let stopped = emit.clone();
            // A panic in the engine's own loop ends the engine, not the app.
            if std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                engine::run(dir, receiver, emit)
            }))
            .is_err()
            {
                stopped.failed("The WhatsApp engine stopped after a bug. Restart WinZap; details are in engine-crash.log.");
            }
        });
    if spawned.is_err() {
        return -3;
    }
    *commands = Some(sender);
    0
}

/// Sends one command as UTF-8, NUL-terminated JSON. Returns 0 when it was
/// queued; answers arrive as events.
///
/// # Safety
/// `json` must point to a NUL-terminated string.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn wz_command(json: *const c_char) -> i32 {
    if json.is_null() {
        return -1;
    }
    let Ok(json) = unsafe { CStr::from_ptr(json) }.to_str() else {
        return -1;
    };
    let Ok(command) = serde_json::from_str::<engine::Command>(json) else {
        return -4;
    };
    let commands = COMMANDS.lock().unwrap_or_else(|poison| poison.into_inner());
    match commands.as_ref() {
        Some(sender) if sender.send(command).is_ok() => 0,
        _ => -2,
    }
}

/// Opens an animated sticker (an animated WebP file; `path` UTF-8 and
/// NUL-terminated) to play, its frames no wider or taller than `side` pixels.
/// Returns a handle for [`wz_anim_next`] and [`wz_anim_close`], with the
/// frames' size in `width` and `height`; null when the file is not an
/// animated WebP or cannot be read. Any thread may use it, one at a time.
///
/// # Safety
/// `path` must point to a NUL-terminated string; `width` and `height` to
/// writable integers.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn wz_anim_open(
    path: *const c_char,
    side: u32,
    width: *mut u32,
    height: *mut u32,
) -> *mut anim::Anim {
    if path.is_null() || width.is_null() || height.is_null() {
        return std::ptr::null_mut();
    }
    let Ok(path) = unsafe { CStr::from_ptr(path) }.to_str() else {
        return std::ptr::null_mut();
    };
    const MAX_ANIM_FILE_BYTES: u64 = 16 * 1024 * 1024;
    let opened = std::panic::catch_unwind(|| {
        let len = std::fs::metadata(path).ok()?.len();
        if len == 0 || len > MAX_ANIM_FILE_BYTES {
            return None;
        }
        std::fs::read(path)
            .ok()
            .and_then(|data| anim::Anim::open(data, side))
    });
    let Ok(Some(opened)) = opened else {
        return std::ptr::null_mut();
    };
    let (frame_width, frame_height) = opened.size();
    unsafe {
        *width = frame_width as u32;
        *height = frame_height as u32;
    }
    Box::into_raw(Box::new(opened))
}

/// Writes the next frame (width × height premultiplied BGRA pixels, `len`
/// bytes) into `pixels`. Returns how long it stays on screen, in
/// milliseconds; 0 after the last frame (or when the call is wrong).
///
/// # Safety
/// `anim` must come from [`wz_anim_open`] and not be closed; `pixels` must
/// point to `len` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn wz_anim_next(anim: *mut anim::Anim, pixels: *mut u8, len: usize) -> i32 {
    if anim.is_null() || pixels.is_null() {
        return 0;
    }
    let anim = unsafe { &mut *anim };
    let out = unsafe { std::slice::from_raw_parts_mut(pixels, len) };
    std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| anim.next(out)))
        .ok()
        .flatten()
        .unwrap_or(0)
}

/// Ends playing: the handle is not used again.
///
/// # Safety
/// `anim` must come from [`wz_anim_open`] and be closed once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn wz_anim_close(anim: *mut anim::Anim) {
    if !anim.is_null() {
        drop(unsafe { Box::from_raw(anim) });
    }
}

/// Calls `callback` whenever a video call has a new frame to draw, with its
/// picture's number, on the thread that decoded it: [`wz_call_frame`] gives it.
#[unsafe(no_mangle)]
pub extern "C" fn wz_call_frames(callback: picture::FrameCallback) {
    picture::tell(callback);
}

/// The newest frame of a video call's picture (`number`, as `call_state` has
/// it), upright (width × height premultiplied BGRA pixels). Its size goes in
/// `width` and `height` (0 with none to draw), and its pixels in `pixels` if
/// `len` is just their size: asked with another size, only the size is told.
/// Any thread may ask.
///
/// # Safety
/// `pixels` must point to `len` writable bytes (or be null, with `len` 0);
/// `width` and `height` to writable integers.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn wz_call_frame(
    number: u32,
    pixels: *mut u8,
    len: usize,
    width: *mut u32,
    height: *mut u32,
) {
    if width.is_null() || height.is_null() {
        return;
    }
    let out = if pixels.is_null() {
        &mut []
    } else {
        unsafe { std::slice::from_raw_parts_mut(pixels, len) }
    };
    let (frame_width, frame_height) = picture::take(number, out);
    unsafe {
        *width = frame_width as u32;
        *height = frame_height as u32;
    }
}

/// Whether a video call's picture (`number`) is looked at: while a group
/// call's window has no room for it, it isn't decoded at all. With 0, whether
/// any is: none while the window is minimized.
#[unsafe(no_mangle)]
pub extern "C" fn wz_call_watched(number: u32, watched: u8) {
    picture::watch(number, watched != 0);
}

/// A new frame of our own camera, for the video call under way: its light
/// and its colors as cameras give them (NV12), each with its rows' length in
/// bytes, taken `age` microseconds ago. It is copied before this returns;
/// without a call to take it, it is not. Any thread may give one.
///
/// # Safety
/// `light` must point to `height` rows of `light_stride` bytes and `colors`
/// to half as many of `colors_stride` (the last row of each may end after
/// `width` bytes).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn wz_camera_frame(
    light: *const u8,
    light_stride: u32,
    colors: *const u8,
    colors_stride: u32,
    width: u32,
    height: u32,
    age: u32,
) {
    let (light_stride, colors_stride) = (light_stride as usize, colors_stride as usize);
    let (width, height) = (width as usize, height as usize);
    if light.is_null()
        || colors.is_null()
        || height < 2
        || light_stride < width
        || colors_stride < width
    {
        return;
    }
    let plane = |start: *const u8, stride: usize, rows: usize| unsafe {
        std::slice::from_raw_parts(start, stride * (rows - 1) + width)
    };
    camera::give(
        (plane(light, light_stride, height), light_stride),
        (plane(colors, colors_stride, height / 2), colors_stride),
        width,
        height,
        std::time::Duration::from_micros(age.into()),
    );
}

/// A new frame of our screen, shared in the video call under way: as Windows
/// draws it (blue, green, red and a byte more for each pixel), in rows of
/// `stride` bytes. One that stands still is to be given again a few times a
/// second: they may have lost some of it. As with the camera's, it is copied
/// before this returns, or not if no call takes it.
///
/// # Safety
/// `pixels` must point to `height` rows of `stride` bytes (the last may end
/// after `width` pixels).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn wz_screen_frame(pixels: *const u8, stride: u32, width: u32, height: u32) {
    let (stride, width, height) = (stride as usize, width as usize, height as usize);
    if pixels.is_null() || height == 0 || stride < width * 4 {
        return;
    }
    let screen = unsafe { std::slice::from_raw_parts(pixels, stride * (height - 1) + width * 4) };
    camera::give_screen(screen, stride, width, height);
}

/// How large a log gets before it is begun anew.
const LOG_LIMIT: u64 = 2 * 1024 * 1024;

/// A log that can't fill the disk, however long WinZap runs and whatever goes
/// wrong again and again: past its limit it is begun anew, and the one before
/// stays beside it ("engine.old.log"), or what filled it (a long history
/// coming in) could not be looked into any more.
struct BoundedLog {
    path: PathBuf,
    before: PathBuf,
    limit: u64,
    file: std::fs::File,
    size: u64,
}

impl BoundedLog {
    fn open(dir: &std::path::Path, name: &str, limit: u64) -> std::io::Result<Self> {
        let path = dir.join(format!("{name}.log"));
        let file = Self::at_end_of(&path)?;
        Ok(Self {
            before: dir.join(format!("{name}.old.log")),
            limit,
            size: file.metadata()?.len(),
            path,
            file,
        })
    }

    fn at_end_of(path: &std::path::Path) -> std::io::Result<std::fs::File> {
        std::fs::OpenOptions::new()
            .create(true)
            .append(true)
            .open(path)
    }

    fn write(&mut self, text: &str) {
        use std::io::Write as _;
        if self.size > self.limit && !self.begin_anew() {
            return;
        }
        if self.file.write_all(text.as_bytes()).is_ok() {
            self.size += text.len() as u64;
        }
    }

    fn begin_anew(&mut self) -> bool {
        if std::fs::rename(&self.path, &self.before).is_ok()
            && let Ok(file) = Self::at_end_of(&self.path)
        {
            self.file = file;
            self.size = 0;
            return true;
        }
        // Something has it open and it can't be kept: emptied, then.
        if std::fs::OpenOptions::new()
            .write(true)
            .truncate(true)
            .open(&self.path)
            .is_ok()
        {
            self.size = 0;
            return true;
        }
        false
    }
}

/// The engine's log, in engine.log beside the archive: what WinZap itself
/// notes (downloads that failed and why, the phone not answering), and the
/// library's warnings.
struct FileLog {
    file: Mutex<BoundedLog>,
}

impl FileLog {
    fn install(dir: &std::path::Path) {
        let Ok(file) = BoundedLog::open(dir, "engine", LOG_LIMIT) else {
            return;
        };
        let logger = Box::leak(Box::new(FileLog {
            file: Mutex::new(file),
        }));
        if log::set_logger(logger).is_ok() {
            log::set_max_level(log::LevelFilter::Info);
        }
    }
}

/// A line without anybody's number or private id: the library names chats and
/// people by them ("…@s.whatsapp.net", "…@lid"), and a log never says whom
/// something is about.
fn without_ids(line: &str) -> std::borrow::Cow<'_, str> {
    let mut kept = String::new();
    let mut from = 0;
    for (at, _) in line.match_indices('@') {
        let before = &line[from..at];
        // With the device after it ("…:12"), or a group's two parts ("…-…").
        let id = before[before
            .trim_end_matches(|sign: char| sign.is_ascii_digit() || ":._-".contains(sign))
            .len()..]
            .trim_start_matches(|sign: char| !sign.is_ascii_digit());
        if id.bytes().filter(u8::is_ascii_digit).count() >= 5 {
            kept.push_str(&before[..before.len() - id.len()]);
            kept.push('…');
            from = at;
        }
    }
    if from == 0 {
        return line.into();
    }
    kept.push_str(&line[from..]);
    kept.into()
}

/// The library's targets whose Info lines are kept too (see `enabled`).
const LIBRARY_INFO: [&str; 8] = [
    "whatsapp_rust::client::lifecycle",
    "whatsapp_rust::client::node_io",
    "Client/OfflineResume",
    "Client/OfflineSync",
    "whatsapp_rust::history_sync",
    "whatsapp_rust::pdo",
    // A group call's places, keys and relay, a few lines each time somebody
    // comes or goes.
    "wacore::voip::engine",
    "whatsapp_rust::voip::call_ingress",
];

impl log::Log for FileLog {
    fn enabled(&self, metadata: &log::Metadata) -> bool {
        // Ours from Info up; the library's from Warn up, it says a lot.
        metadata.target().starts_with("winzap")
            || metadata.level() <= log::Level::Warn
            // How a stuck collection is recovered (asked of the phone, applied).
            || (metadata.level() <= log::Level::Info && metadata.target().contains("AppState"))
            // How a connection came up and what it was handed: the offline
            // queue, the phone's history and what was asked of the phone.
            // A few lines a connection, for when messages go missing.
            || (metadata.level() <= log::Level::Info && LIBRARY_INFO.iter().any(|target| metadata.target().starts_with(target)))
    }

    fn log(&self, record: &log::Record) {
        if !self.enabled(record.metadata()) {
            return;
        }
        let seconds = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|elapsed| elapsed.as_secs())
            .unwrap_or(0);
        if let Ok(mut file) = self.file.lock() {
            file.write(&format!(
                "{seconds} {} {}: {}\n",
                record.level(),
                record.target(),
                without_ids(&record.args().to_string())
            ));
        }
    }

    fn flush(&self) {
        if let Ok(mut log) = self.file.lock() {
            use std::io::Write as _;
            let _ = log.file.flush();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_log_is_begun_anew_while_it_is_written() {
        let dir = std::env::temp_dir().join(format!("winzap-log-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let mut log = BoundedLog::open(&dir, "engine", 100).unwrap();
        for line in 0..1_000 {
            log.write(&format!("line {line:03}\n"));
        }
        let now = std::fs::read_to_string(dir.join("engine.log")).unwrap();
        let before = std::fs::read_to_string(dir.join("engine.old.log")).unwrap();
        assert!(now.len() <= 110 && before.len() <= 110);
        // The newest lines are there, on from where the one before ends.
        assert!(format!("{before}{now}").ends_with("line 997\nline 998\nline 999\n"));
        assert_eq!(std::fs::read_dir(&dir).unwrap().count(), 2);

        // One grown too large before, and opened again.
        drop(log);
        std::fs::write(dir.join("engine.log"), "x".repeat(500)).unwrap();
        let mut log = BoundedLog::open(&dir, "engine", 100).unwrap();
        log.write("after\n");
        assert_eq!(
            std::fs::read_to_string(dir.join("engine.log")).unwrap(),
            "after\n"
        );
        assert_eq!(
            std::fs::metadata(dir.join("engine.old.log")).unwrap().len(),
            500
        );
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn a_log_names_nobody() {
        for (line, kept) in [
            (
                "Asking 123456789012345@lid to send it",
                "Asking …@lid to send it",
            ),
            (
                "from 905551112233:12@s.whatsapp.net.",
                "from …@s.whatsapp.net.",
            ),
            ("chat:905551112233-1600000000@g.us", "chat:…@g.us"),
            (
                "905551112233@s.whatsapp.net, 123456789012345.1:3@lid",
                "…@s.whatsapp.net, …@lid",
            ),
            (
                "v3 of 12 parts, 4096 bytes in 250 ms",
                "v3 of 12 parts, 4096 bytes in 250 ms",
            ),
            (
                "status@broadcast, to 0@s.whatsapp.net",
                "status@broadcast, to 0@s.whatsapp.net",
            ),
        ] {
            assert_eq!(without_ids(line), kept);
        }
    }
}
