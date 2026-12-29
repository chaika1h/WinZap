//! OpenH264, which makes a video call's pictures H.264 and back: Cisco's own
//! copy of it, which isn't in WinZap but is fetched from Cisco, once, onto the
//! computer it is to run on. Cisco answers for what H.264's patents cost for
//! that copy alone, and when whoever has it can turn it off (the terms are in
//! `app/Assets/OpenH264-LICENSE.txt`, and Settings shows them). It is loaded
//! only if it is the very one meant here.
//!
//! A call needn't wait for it: its pictures begin once it is there.

use std::io::Read;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::Duration;

use openh264::OpenH264API;
use openh264::decoder::{Decoder, DecoderConfig};
use openh264::encoder::{Encoder, EncoderConfig};
use sha2::Digest;
use tokio::sync::Notify;
use tokio::task::AbortHandle;

/// One of Cisco's files.
struct Build {
    name: &'static str,
    /// The SHA-256 of what is fetched, which is packed (`.bz2`). What is in it
    /// the library checks, each time it loads it.
    packed: &'static str,
}

/// The version the library here is made for, and the tests run on (theirs is
/// built from its source).
#[cfg(all(windows, target_arch = "x86_64"))]
const BUILD: Option<Build> = Some(Build {
    name: "openh264-2.7.0-win64.dll",
    packed: "7073fda55e904ac515f787d9728c4bcf9965ec7c91c9f84eae3f260ef9b9b37c",
});
/// So that all this can be tried where the tests run too.
#[cfg(all(target_os = "linux", target_arch = "x86_64"))]
const BUILD: Option<Build> = Some(Build {
    name: "libopenh264-2.7.0-linux64.8.so",
    packed: "44ad0dd2c5af2bac84d26f89f2eb4e268708b8739323d15d33837f7221ce4980",
});
#[cfg(not(any(
    all(windows, target_arch = "x86_64"),
    all(target_os = "linux", target_arch = "x86_64")
)))]
const BUILD: Option<Build> = None;

const CISCO: &str = "https://ciscobinary.openh264.org/";
/// No more than this is taken: packed it is half a megabyte, else one or two.
const PACKED_MOST: u64 = 4 << 20;
const WHOLE_MOST: u64 = 16 << 20;
const PATIENCE: Duration = Duration::from_secs(60);
/// How long after one that failed it is tried again, each time longer; a video
/// call tries at once.
const AGAIN: [Duration; 4] = [
    Duration::from_secs(30),
    Duration::from_secs(2 * 60),
    Duration::from_secs(10 * 60),
    Duration::from_secs(60 * 60),
];

/// How it stands with it.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum State {
    /// The user doesn't want it: calls have voice only.
    Off,
    /// On its way.
    Getting,
    Ready,
    /// It couldn't be had. It is tried again.
    Failed,
}

impl State {
    pub fn name(self) -> &'static str {
        match self {
            Self::Off => "off",
            Self::Getting => "getting",
            Self::Ready => "ready",
            Self::Failed => "failed",
        }
    }
}

struct Codec {
    state: State,
    file: Option<PathBuf>,
    /// How often it was turned on or off: what is still under way from before
    /// has no say any more.
    turn: u64,
    keeper: Option<AbortHandle>,
}

static CODEC: Mutex<Codec> = Mutex::new(Codec {
    state: State::Off,
    file: None,
    turn: 0,
    keeper: None,
});
/// Rung when it is needed and isn't there.
static NEEDED: Notify = Notify::const_new();

fn codec() -> MutexGuard<'static, Codec> {
    CODEC.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Turns it on, and gets it into `folder` if it isn't there yet, or off, and
/// takes it away. `tell` hears how it stands with it, now and from now on.
pub fn turn(on: bool, folder: &Path, tell: impl Fn(State) + Send + Sync + 'static) {
    let Some(build) = BUILD else {
        tell(State::Failed);
        return;
    };
    let file = folder.join(build.name);
    let mut codec = codec();
    if let Some(keeper) = codec.keeper.take() {
        keeper.abort();
    }
    codec.turn += 1;
    codec.file = Some(file.clone());
    codec.state = if on { State::Getting } else { State::Off };
    tell(codec.state);
    if on {
        let keeper = tokio::spawn(keep(codec.turn, build, file, tell));
        codec.keeper = Some(keeper.abort_handle());
    } else {
        // Windows keeps one that a call still uses: it goes with the next start.
        let _ = std::fs::remove_file(file);
    }
}

/// Whether the user doesn't want it.
pub fn is_off() -> bool {
    !cfg!(test) && codec().state == State::Off
}

/// A call is about to need it: if it couldn't be had, it is tried again now.
pub fn needed() {
    if codec().state == State::Failed {
        NEEDED.notify_one();
    }
}

/// Reads a picture; None while it isn't there.
pub fn decoder() -> Result<Option<Decoder>, openh264::Error> {
    api()
        .map(|api| Decoder::with_api_config(api, DecoderConfig::new()))
        .transpose()
}

/// Makes a picture; None while it isn't there.
pub fn encoder(config: EncoderConfig) -> Result<Option<Encoder>, openh264::Error> {
    api()
        .map(|api| Encoder::with_api_config(api, config))
        .transpose()
}

/// The tests have their own, built from its source.
#[cfg(test)]
fn api() -> Option<OpenH264API> {
    Some(OpenH264API::from_source())
}

#[cfg(not(test))]
fn api() -> Option<OpenH264API> {
    let file = {
        let codec = codec();
        if codec.state != State::Ready {
            return None;
        }
        codec.file.clone()?
    };
    load(&file)
        .inspect_err(|error| {
            // It was there, and is gone, or another: it is got again.
            log::warn!("OpenH264 can't be loaded any more: {error}");
            let mut codec = codec();
            if codec.state == State::Ready {
                codec.state = State::Failed;
                NEEDED.notify_one();
            }
        })
        .ok()
}

/// Loads it, if it is one of Cisco's that the library knows.
fn load(file: &Path) -> Result<OpenH264API, String> {
    OpenH264API::from_blob_path(file).map_err(|error| error.to_string())
}

/// Sees to it that it is there, for as long as it is turned on.
async fn keep(turn: u64, build: Build, file: PathBuf, tell: impl Fn(State)) {
    let is = |state| {
        let mut codec = codec();
        if codec.turn != turn {
            return false;
        }
        codec.state = state;
        tell(state);
        true
    };
    let address = format!("{CISCO}{}.bz2", build.name);
    let mut failed = 0;
    loop {
        let (address, its) = (address.clone(), file.clone());
        let got = tokio::task::spawn_blocking(move || ready(&address, build.packed, &its))
            .await
            .unwrap_or_else(|error| Err(error.to_string()));
        match got {
            Ok(()) => {
                failed = 0;
                if !is(State::Ready) {
                    return;
                }
                NEEDED.notified().await;
            }
            Err(error) => {
                log::warn!("OpenH264 couldn't be had: {error}");
                if !is(State::Failed) {
                    return;
                }
                let wait = AGAIN[failed.min(AGAIN.len() - 1)];
                failed += 1;
                let _ = tokio::time::timeout(wait, NEEDED.notified()).await;
            }
        }
        if !is(State::Getting) {
            return;
        }
    }
}

/// It is there and can be loaded, if need be after it was fetched.
fn ready(address: &str, packed: &str, file: &Path) -> Result<(), String> {
    // One at a time: turned off and on again, the one before may still write.
    static ONE: Mutex<()> = Mutex::new(());
    let _one = ONE.lock().unwrap_or_else(PoisonError::into_inner);
    if file.exists() {
        match load(file) {
            Ok(_) => return Ok(()),
            Err(error) => log::warn!("the OpenH264 here isn't right, fetching it again: {error}"),
        }
    }
    fetch(address, packed, file)?;
    load(file)?;
    let shown = file
        .file_name()
        .and_then(|name| name.to_str())
        .unwrap_or("openh264.dll");
    log::info!("OpenH264 fetched from Cisco ({shown})");
    leave_others_behind(file);
    Ok(())
}

/// Fetches what is at `address`, if it is what `packed` says, and unpacks it
/// into `file`.
fn fetch(address: &str, packed: &str, file: &Path) -> Result<(), String> {
    let agent: ureq::Agent = ureq::Agent::config_builder()
        .timeout_global(Some(PATIENCE))
        // Not led away to a place that isn't safe.
        .https_only(address.starts_with("https://"))
        .build()
        .into();
    let got = agent
        .get(address)
        .call()
        .map_err(|error| error.to_string())?
        .body_mut()
        .with_config()
        .limit(PACKED_MOST)
        .read_to_vec()
        .map_err(|error| error.to_string())?;
    let is = sha2::Sha256::digest(&got)
        .iter()
        .map(|byte| format!("{byte:02x}"))
        .collect::<String>();
    if is != packed {
        return Err(format!("{address} isn't what it should be: {is}"));
    }
    let mut whole = Vec::new();
    bzip2::read::BzDecoder::new(got.as_slice())
        .take(WHOLE_MOST)
        .read_to_end(&mut whole)
        .map_err(|error| error.to_string())?;
    // Whole or not at all, whenever this ends.
    let new = file.with_extension("new");
    file.parent()
        .map_or(Ok(()), std::fs::create_dir_all)
        .and_then(|()| std::fs::write(&new, &whole))
        .and_then(|()| std::fs::rename(&new, file))
        .map_err(|error| format!("couldn't write OpenH264: {error}"))
}

/// Takes away the versions from before, of an older WinZap.
fn leave_others_behind(file: &Path) {
    let Some(others) = file.parent().and_then(|folder| folder.read_dir().ok()) else {
        return;
    };
    for other in others.flatten() {
        if other.path() != file && other.file_name().to_string_lossy().contains("openh264-") {
            let _ = std::fs::remove_file(other.path());
        }
    }
}

#[cfg(test)]
mod tests {
    use std::io::Write;
    use std::net::TcpListener;

    use super::*;

    /// A place that gives `body` to whoever asks, so many times.
    fn place(body: Vec<u8>, times: usize) -> String {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let address = format!("http://{}/it.bz2", listener.local_addr().unwrap());
        std::thread::spawn(move || {
            for stream in listener.incoming().take(times) {
                let mut stream = stream.unwrap();
                let mut asked = [0; 4096];
                let _ = stream.read(&mut asked);
                let head = format!(
                    "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                    body.len()
                );
                let _ = stream.write_all(head.as_bytes());
                let _ = stream.write_all(&body);
            }
        });
        address
    }

    fn folder(name: &str) -> PathBuf {
        let folder = std::env::temp_dir().join(format!("winzap-{name}-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&folder);
        folder
    }

    fn packed(whole: &[u8]) -> (Vec<u8>, String) {
        let mut packs = bzip2::write::BzEncoder::new(Vec::new(), bzip2::Compression::best());
        packs.write_all(whole).unwrap();
        let packed = packs.finish().unwrap();
        let is = sha2::Sha256::digest(&packed)
            .iter()
            .map(|byte| format!("{byte:02x}"))
            .collect();
        (packed, is)
    }

    #[test]
    fn only_what_is_meant_is_kept_and_whole() {
        let folder = folder("h264-fetch");
        let file = folder.join("openh264-9.dll");
        let whole: Vec<u8> = (0..300_000u32).flat_map(u32::to_le_bytes).collect();
        let (body, is) = packed(&whole);
        let address = place(body, 2);
        // Another than the one meant: nothing is left of it.
        assert!(fetch(&address, &"0".repeat(64), &file).is_err());
        assert!(!folder.exists());
        fetch(&address, &is, &file).unwrap();
        assert_eq!(std::fs::read(&file).unwrap(), whole);
        // Nothing but it is there after, and nothing of the ones before.
        std::fs::write(folder.join("openh264-8.dll"), b"old").unwrap();
        std::fs::write(folder.join("mine.txt"), b"not ours").unwrap();
        leave_others_behind(&file);
        let mut left: Vec<_> = folder
            .read_dir()
            .unwrap()
            .map(|one| one.unwrap().file_name().into_string().unwrap())
            .collect();
        left.sort();
        assert_eq!(left, ["mine.txt", "openh264-9.dll"]);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn one_that_is_not_ciscos_is_not_loaded() {
        let folder = folder("h264-load");
        let file = folder.join("openh264-9.dll");
        let (body, is) = packed(b"MZ, but nothing Cisco made");
        // It comes as it was meant to, and still isn't loaded.
        let error = ready(&place(body, 1), &is, &file).unwrap_err();
        assert!(!error.is_empty());
        assert!(load(&file).is_err());
        std::fs::remove_dir_all(folder).unwrap();
    }

    /// Fetches Cisco's own (or takes the one in `OPENH264_AT`), and makes and
    /// reads a picture with it: `cargo test ciscos_own -- --ignored`.
    #[test]
    #[ignore = "asks Cisco's server"]
    fn ciscos_own_makes_pictures_and_reads_them() {
        let build = BUILD.unwrap();
        let folder = std::env::var_os("OPENH264_AT").map_or_else(|| folder("h264"), PathBuf::from);
        let file = folder.join(build.name);
        ready(&format!("{CISCO}{}.bz2", build.name), build.packed, &file).unwrap();
        crate::camera::tests::makes_and_reads(|| load(&file).unwrap());
    }
}
