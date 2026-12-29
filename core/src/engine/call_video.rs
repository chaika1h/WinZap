//! What a video call shows: the other side's picture, on a thread of its
//! own, from the pieces the library puts together to the frame the window
//! draws ([`crate::picture`]). A group's come all by one way, and are sorted
//! here to a thread for each person. What they see of us is in `call_camera`.

use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use tokio::sync::mpsc;
use whatsapp_rust::Jid;
use whatsapp_rust::types::call::VideoState;
use whatsapp_rust::voip::{CallHandle, KeyframeUrgency, VideoFrame, VideoSink};

use super::Input;
use super::call_camera::Camera;
use super::call_health::Health;
use super::calling::CallInput;
use crate::h264;
use crate::picture::{Decoder, Seen};

/// Pieces that may wait for the thread, which is far faster than they come.
const WAITING: usize = 32;
/// With this many waiting, frames are decoded but not drawn, to catch up.
const BEHIND: usize = 3;
/// Nothing for this long: the picture is gone, not just late.
const GONE: Duration = Duration::from_secs(4);
/// How often the log says how the picture is doing.
const SAID: Duration = Duration::from_secs(30);
/// In a group everyone is asked for a frame that stands alone, whoever's
/// picture needs one: not again before this long.
const ASKED_APART: Duration = Duration::from_secs(2);
/// Those whose pictures are decoded at once at most: a group call's size.
const MOST: usize = 32;

/// A video call's pictures: ours, as they see it, and theirs.
#[derive(Clone)]
pub(super) struct Sight {
    pub camera: Camera,
    pub screen: Screen,
    /// How the two do.
    pub health: Health,
}

/// A call's pictures, once it has them: from its start, or since it became a
/// video call.
pub(super) type Sights = Arc<OnceLock<Sight>>;

impl Sight {
    /// Ready for a call, a `group`'s or not, with our camera on or not; None
    /// when there are to be no pictures (the call goes on with voice). With
    /// what reads and makes them still on its way, they begin once it is there.
    pub fn open(
        generation: u64,
        inputs: &mpsc::UnboundedSender<Input>,
        camera_on: bool,
        group: bool,
    ) -> Option<Self> {
        if h264::is_off() {
            log::info!("call: OpenH264 is turned off, so voice only");
            return None;
        }
        h264::needed();
        let health = Health::default();
        let screen = if group {
            Screen::of_group(generation, inputs, health.clone())
        } else {
            Screen::open(generation, inputs, health.clone())?
        };
        let inputs = inputs.clone();
        let failed = move || {
            let _ = inputs.send(Input::Call(CallInput::CameraFailed { generation }));
        };
        let camera = Camera::open(camera_on, health.clone(), failed)?;
        Some(Self {
            camera,
            screen,
            health,
        })
    }

    /// The call is over: both threads end.
    pub fn close(&self) {
        self.camera.close();
        self.screen.close();
    }
}

/// Where the library puts the other side's picture, or a group's.
#[derive(Clone)]
pub(super) struct Screen {
    pieces: async_channel::Sender<VideoFrame>,
    call: Arc<OnceLock<CallHandle>>,
    /// They turned their camera off: what still comes isn't shown. (Of a
    /// group's people the engine knows it.)
    off: Arc<AtomicBool>,
    said: Arc<Mutex<Said>>,
    health: Health,
}

/// What the engine knows of single pictures, by their numbers.
#[derive(Default)]
struct Said {
    /// They are a shared screen's: nothing comes while nothing happens on it,
    /// and what was last seen is as it is.
    still: HashSet<u32>,
    /// Whose they were left the call: what is still to come begins another.
    over: HashSet<u32>,
}

fn said(said: &Mutex<Said>) -> MutexGuard<'_, Said> {
    said.lock().unwrap_or_else(PoisonError::into_inner)
}

/// What a state says of a camera, if it says something.
pub(super) fn camera_on(state: VideoState) -> Option<bool> {
    match state {
        VideoState::Enabled | VideoState::UpgradeAccept => Some(true),
        state if state == VideoState::Paused || state.is_inactive_for_call_mode() => Some(false),
        _ => None,
    }
}

impl VideoSink for Screen {
    fn playout(&self) -> async_channel::Sender<VideoFrame> {
        self.pieces.clone()
    }
}

impl Screen {
    /// Ready for a person's picture; None when it can't be decoded (the call
    /// goes on with voice). The engine is told when it shows, and when not.
    /// Should somebody be added to the call, it goes on as a group's.
    pub fn open(
        generation: u64,
        inputs: &mpsc::UnboundedSender<Input>,
        health: Health,
    ) -> Option<Self> {
        let (call, off) = (Arc::<OnceLock<CallHandle>>::default(), Arc::default());
        let asked = call.clone();
        let ask = move |urgency| {
            if let Some(call) = asked.get() {
                call.request_peer_keyframe(urgency);
            }
        };
        let told = inputs.clone();
        let shows = move |number| {
            let _ = told.send(Input::Call(CallInput::Picture {
                generation,
                of: None,
                number,
            }));
        };
        let said = Arc::<Mutex<Said>>::default();
        let ways = Ways {
            passes: false,
            off: Arc::clone(&off),
            said: said.clone(),
        };
        let theirs = begin(ways, health.clone(), ask, shows)?;
        let (pieces, waiting) = async_channel::bounded(WAITING);
        let each = each(generation, inputs, call.clone(), said.clone());
        tokio::spawn(sort(waiting, Some(theirs), each));
        Some(Self {
            pieces,
            call,
            off,
            said,
            health,
        })
    }

    /// Ready for a group call's pictures: each person's begins with its first
    /// piece, and the engine is told whose shows.
    pub fn of_group(
        generation: u64,
        inputs: &mpsc::UnboundedSender<Input>,
        health: Health,
    ) -> Self {
        let (pieces, waiting) = async_channel::bounded(WAITING);
        let call = Arc::<OnceLock<CallHandle>>::default();
        let said = Arc::<Mutex<Said>>::default();
        let each = each(generation, inputs, call.clone(), said.clone());
        tokio::spawn(sort(waiting, None, each));
        Self {
            pieces,
            call,
            off: Arc::default(),
            said,
            health,
        }
    }

    /// The call it is of, once there is one.
    pub fn of(&self, call: &CallHandle) {
        let _ = self.call.set(call.clone());
    }

    /// The call is over: its thread ends, whoever still holds the screen.
    pub fn close(&self) {
        self.pieces.close();
    }

    /// The call has video from now on, whatever they said before.
    pub fn begins(&self) {
        self.off.store(false, Ordering::Relaxed);
    }

    /// Which of the pictures are shared screens.
    pub fn may_stand_still(&self, still: HashSet<u32>) {
        let mut said = said(&self.said);
        if said.still == still {
            return;
        }
        if !still.is_empty() {
            // What came just now may be the last for long.
            self.health.no_frames();
        }
        said.still = still;
    }

    /// Whose picture it was left the call. Back again, they aren't shown with
    /// what was last seen of them, but once there is something new.
    pub fn has_left(&self, number: u32) {
        said(&self.said).over.insert(number);
    }

    /// What they said of their camera.
    pub fn camera_is(&self, state: VideoState) {
        let Some(on) = camera_on(state) else {
            return;
        };
        self.off.store(!on, Ordering::Relaxed);
        if !on {
            self.health.no_frames();
        }
    }
}

/// Whether everyone may be asked again.
fn is_due(asked: &Mutex<Option<Instant>>, now: Instant) -> bool {
    let mut asked = asked.lock().unwrap_or_else(PoisonError::into_inner);
    let due = asked.is_none_or(|at| now >= at + ASKED_APART);
    if due {
        *asked = Some(now);
    }
    due
}

/// What a picture goes by.
struct Ways {
    /// It is over once nothing came for a while.
    passes: bool,
    /// It isn't to be shown.
    off: Arc<AtomicBool>,
    said: Arc<Mutex<Said>>,
}

impl Ways {
    /// Nothing need come for it to be there.
    fn stands_still(&self, number: u32) -> bool {
        said(&self.said).still.contains(&number)
    }

    fn is_over(&self, number: u32) -> bool {
        said(&self.said).over.remove(&number)
    }
}

/// Begins a picture, and gives where its pieces go; None when it can't.
fn begin(
    ways: Ways,
    health: Health,
    ask: impl Fn(KeyframeUrgency) + Send + 'static,
    shows: impl Fn(u32) + Send + 'static,
) -> Option<async_channel::Sender<VideoFrame>> {
    let decoder = Decoder::new();
    let (pieces, waiting) = async_channel::bounded(WAITING);
    let runtime = tokio::runtime::Handle::current();
    std::thread::Builder::new()
        .name("call picture".into())
        .spawn(move || {
            follow(&runtime, decoder, &waiting, &ways, &health, ask, shows);
        })
        .inspect_err(|error| log::warn!("call: no thread for a picture: {error}"))
        .ok()?;
    Some(pieces)
}

/// Begins the picture of one of a group's people.
fn each(
    generation: u64,
    inputs: &mpsc::UnboundedSender<Input>,
    asked: Arc<OnceLock<CallHandle>>,
    knows: Arc<Mutex<Said>>,
) -> impl Fn(&Jid) -> Option<async_channel::Sender<VideoFrame>> + Send + 'static {
    let inputs = inputs.clone();
    let apart = Arc::new(Mutex::new(None));
    move |who| {
        let (call, apart) = (asked.clone(), apart.clone());
        let ask = move |_| {
            if let Some(call) = call.get()
                && is_due(&apart, Instant::now())
            {
                call.request_peer_keyframe(KeyframeUrgency::Immediate);
            }
        };
        let (inputs, of) = (inputs.clone(), who.clone());
        let shows = move |number| {
            let _ = inputs.send(Input::Call(CallInput::Picture {
                generation,
                of: Some(of.clone()),
                number,
            }));
        };
        let ways = Ways {
            passes: true,
            off: Arc::default(),
            said: knows.clone(),
        };
        // Its own health: how theirs comes says nothing of ours.
        begin(ways, Health::default(), ask, shows)
    }
}

/// Passes a group's pieces on, each to the picture of who it is from, which
/// `begin` gives when there is none (yet, or any more). A person's have no
/// name on them and go to `one`, until the first that has: somebody was added
/// to the call, and theirs come by name from then on as well.
async fn sort(
    pieces: async_channel::Receiver<VideoFrame>,
    mut one: Option<async_channel::Sender<VideoFrame>>,
    begin: impl Fn(&Jid) -> Option<async_channel::Sender<VideoFrame>>,
) {
    let mut pictures: HashMap<Jid, async_channel::Sender<VideoFrame>> = HashMap::new();
    while let Ok(piece) = pieces.recv().await {
        // The call is over: what still waits is for nobody.
        if pieces.is_closed() {
            break;
        }
        let Some(who) = piece.sender.as_ref().map(Jid::to_non_ad) else {
            if let Some(one) = &one {
                let _ = one.try_send(piece);
            }
            continue;
        };
        one = None;
        let picture = match pictures.get(&who).filter(|picture| !picture.is_closed()) {
            Some(picture) => picture,
            None => {
                pictures.retain(|_, picture| !picture.is_closed());
                if pictures.len() >= MOST {
                    continue;
                }
                let Some(picture) = begin(&who) else {
                    continue;
                };
                pictures.entry(who).insert_entry(picture).into_mut()
            }
        };
        // One without room for it notices what it misses.
        let _ = picture.try_send(piece);
    }
}

/// Decodes the pieces as they come, till the call lets go of the screen; one
/// that passes, till none come. `shows` is told the picture's number when
/// there is something to see, and 0 when there no longer is.
fn follow(
    runtime: &tokio::runtime::Handle,
    mut decoder: Decoder,
    pieces: &async_channel::Receiver<VideoFrame>,
    ways: &Ways,
    health: &Health,
    ask: impl Fn(KeyframeUrgency),
    shows: impl Fn(u32),
) {
    let mut showing = false;
    let number = decoder.number();
    let mut show = |on: bool| {
        if showing != on {
            showing = on;
            shows(if on { number } else { 0 });
        }
    };
    let mut so_far = SoFar::default();
    loop {
        let next = runtime.block_on(async { tokio::time::timeout(GONE, pieces.recv()).await });
        let piece = match next {
            Ok(Ok(piece)) => piece,
            Ok(Err(_)) => break,
            Err(_) if ways.stands_still(number) => continue,
            Err(_) if ways.passes => break,
            Err(_) => {
                show(false);
                continue;
            }
        };
        // The call is over: what still waits is for nobody.
        if pieces.is_closed() || ways.is_over(number) {
            break;
        }
        if ways.off.load(Ordering::Relaxed) {
            decoder.skipped();
            health.no_frames();
            show(false);
            continue;
        }
        // Not looked at (a minimized window, or one without room): no work
        // for it.
        if !decoder.is_watched() {
            decoder.skipped();
            health.no_frames();
            continue;
        }
        let draw = pieces.len() < BEHIND;
        let began = Instant::now();
        let seen = decoder.next(&piece.data, piece.keyframe, piece.orientation, draw);
        so_far.count(&seen, draw, began.elapsed(), piece.orientation);
        let (moments, turned) = decoder.moments();
        if moments > 0 {
            so_far.moments += moments;
            log::info!("a call's picture: {turned} frames turned another way left out");
        }
        match seen {
            Seen::Frame(..) => {
                if ways.stands_still(number) {
                    // The next may be long in coming, with nothing wrong.
                    health.no_frames();
                } else {
                    health.frame(Instant::now());
                }
                if draw {
                    show(true);
                }
            }
            // It came as it should; the last one stands a moment longer.
            Seen::Turning => health.frame(Instant::now()),
            Seen::Nothing => {}
            Seen::Lost | Seen::Broken { shown: false } => {
                health.frame_lost(Instant::now());
                ask(KeyframeUrgency::Immediate);
            }
            // Still none that stands alone: asked for less often, not to
            // crowd a line that is as bad as this.
            Seen::Broken { shown: true } => {
                health.frame_lost(Instant::now());
                ask(KeyframeUrgency::Coalesced);
                if draw {
                    show(true);
                }
            }
        }
    }
    show(false);
    so_far.say();
}

/// How the picture is doing, for the log.
#[derive(Default)]
struct SoFar {
    since: Option<Instant>,
    frames: u32,
    drawn: u32,
    lost: u32,
    /// Broken off since then, and how often and how long at most before.
    broken: Option<Instant>,
    breaks: u32,
    longest: Duration,
    /// How often it was turned another way for a moment only.
    moments: u32,
    took: Duration,
    slowest: Duration,
    size: (usize, usize),
    orientation: u8,
}

impl SoFar {
    fn count(&mut self, seen: &Seen, drawn: bool, took: Duration, orientation: u8) {
        let since = *self.since.get_or_insert_with(Instant::now);
        self.took += took;
        self.slowest = self.slowest.max(took);
        match *seen {
            Seen::Frame(width, height) => {
                // The first, or another size: said at once.
                if self.size != (width, height) || self.orientation != orientation {
                    self.size = (width, height);
                    self.orientation = orientation;
                    log::info!("a call's picture: {width}x{height}, turned {orientation}");
                }
                self.frames += 1;
                self.drawn += u32::from(drawn);
                if let Some(broken) = self.broken.take() {
                    self.longest = self.longest.max(broken.elapsed());
                }
            }
            Seen::Lost | Seen::Broken { .. } => {
                self.lost += 1;
                // Before its first frame it only begins.
                if self.size.0 > 0 && self.broken.is_none() {
                    self.broken = Some(Instant::now());
                    self.breaks += 1;
                }
            }
            Seen::Turning => self.frames += 1,
            Seen::Nothing => {}
        }
        if since.elapsed() >= SAID {
            self.say();
        }
    }

    fn say(&mut self) {
        let Some(since) = self.since.take() else {
            return;
        };
        let all = (self.frames + self.lost).max(1);
        log::info!(
            "a call's picture: {}x{}, {} frames in {:.0} s ({} drawn), {} without what they need ({} times, {:.1} s at most), turned for a moment {} times, {:.1} ms each (slowest {:.1})",
            self.size.0,
            self.size.1,
            self.frames,
            since.elapsed().as_secs_f32(),
            self.drawn,
            self.lost,
            self.breaks,
            self.longest
                .max(self.broken.map_or(Duration::ZERO, |since| since.elapsed()))
                .as_secs_f32(),
            self.moments,
            self.took.as_secs_f32() * 1000.0 / all as f32,
            self.slowest.as_secs_f32() * 1000.0
        );
        *self = Self {
            size: self.size,
            orientation: self.orientation,
            broken: self.broken,
            ..Self::default()
        };
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::picture;
    use crate::picture::tests::{ALONE, colors, pieces, take};

    #[test]
    fn a_calls_picture_shows_while_their_camera_is_on() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let runtime = tokio::runtime::Builder::new_multi_thread()
            .enable_time()
            .build()
            .unwrap();
        let (give, waiting) = async_channel::bounded(WAITING);
        let off = Arc::new(AtomicBool::new(false));
        let told = Arc::new(Mutex::new(Vec::new()));
        let asked = Arc::new(Mutex::new(0));
        let thread = {
            let (told, asked) = (told.clone(), asked.clone());
            let ways = Ways {
                passes: false,
                off: off.clone(),
                said: Arc::default(),
            };
            let handle = runtime.handle().clone();
            std::thread::spawn(move || {
                follow(
                    &handle,
                    Decoder::new(),
                    &waiting,
                    &ways,
                    &Health::default(),
                    |_| *asked.lock().unwrap() += 1,
                    |number| told.lock().unwrap().push(number > 0),
                );
            })
        };
        let pieces = pieces(320, 180, 3);
        let send = |at: usize| {
            let piece = VideoFrame::builder()
                .data(pieces[at].clone())
                .keyframe(at == 0)
                .orientation(1)
                .timestamp(0)
                .generation(1)
                .build();
            give.send_blocking(piece).unwrap();
            // As they come in a call: one after another, not all at once.
            while !give.is_empty() {
                std::thread::sleep(Duration::from_millis(1));
            }
            std::thread::sleep(Duration::from_millis(60));
        };
        // Joined in the middle: one that stands alone is asked for.
        send(1);
        assert_eq!((told.lock().unwrap().len(), *asked.lock().unwrap()), (0, 1));
        send(0);
        send(1);
        assert_eq!(*told.lock().unwrap(), [true]);
        assert_eq!(colors(), "gwrb");
        // Their camera off, then on again.
        off.store(true, Ordering::Relaxed);
        send(2);
        assert_eq!(*told.lock().unwrap(), [true, false]);
        off.store(false, Ordering::Relaxed);
        send(2);
        assert_eq!(*asked.lock().unwrap(), 2);
        send(0);
        assert_eq!(*told.lock().unwrap(), [true, false, true]);
        // Minimized: nothing decoded, still theirs to show.
        picture::watch(0, false);
        send(1);
        picture::watch(0, true);
        send(2);
        assert_eq!(*asked.lock().unwrap(), 3);
        // Over, though the library may still hold its end.
        let theirs = give.clone();
        give.close();
        assert!(theirs.is_closed());
        thread.join().unwrap();
        assert_eq!(*told.lock().unwrap(), [true, false, true, false]);
        assert_eq!(take(&mut []), (0, 0));
    }

    #[test]
    fn a_groups_pieces_go_each_to_their_persons_picture() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let runtime = tokio::runtime::Builder::new_multi_thread()
            .enable_time()
            .build()
            .unwrap();
        let (give, waiting) = async_channel::bounded(WAITING);
        let shown = Arc::new(Mutex::new(HashMap::<String, u32>::new()));
        let shows = shown.clone();
        let known = Arc::<Mutex<Said>>::default();
        let knows = known.clone();
        // It began as one person's.
        let alone = Arc::new(Mutex::new(Vec::new()));
        let seen = alone.clone();
        let ways = Ways {
            passes: false,
            off: Arc::default(),
            said: known.clone(),
        };
        let tell = move |number| seen.lock().unwrap().push(number != 0);
        let one = {
            let _in = runtime.enter();
            begin(ways, Health::default(), |_| {}, tell).unwrap()
        };
        let task = runtime.spawn(sort(waiting, Some(one), move |who| {
            let (who, shows) = (who.to_string(), shows.clone());
            let ways = Ways {
                passes: true,
                off: Arc::default(),
                said: knows.clone(),
            };
            begin(
                ways,
                Health::default(),
                |_| {},
                move |number| {
                    shows.lock().unwrap().insert(who.clone(), number);
                },
            )
        }));
        let (wide, small) = (pieces(320, 180, 2), pieces(160, 90, 2));
        let unnamed = VideoFrame::builder()
            .data(wide[0].clone())
            .keyframe(true)
            .orientation(0)
            .timestamp(0)
            .generation(1)
            .build();
        give.send_blocking(unnamed).unwrap();
        std::thread::sleep(Duration::from_millis(200));
        assert_eq!(*alone.lock().unwrap(), [true]);
        assert!(shown.lock().unwrap().is_empty());
        let send = |at: usize| {
            for (from, pieces, turned) in [("1:3@lid", &wide, 0), ("2@lid", &small, 1)] {
                let piece = VideoFrame::builder()
                    .data(pieces[at].clone())
                    .keyframe(at == 0)
                    .orientation(turned)
                    .sender(from.parse().unwrap())
                    .timestamp(0)
                    .generation(1)
                    .build();
                give.send_blocking(piece).unwrap();
            }
            std::thread::sleep(Duration::from_millis(200));
        };
        send(0);
        // Somebody was added: the one picture is over, and each has theirs.
        assert_eq!(*alone.lock().unwrap(), [true, false]);
        send(1);
        let first = shown.lock().unwrap().clone();
        // One left the call: what comes of them from then on is another
        // picture, once it stands alone.
        said(&known).over.insert(first["2@lid"]);
        send(1);
        assert_eq!(shown.lock().unwrap()["2@lid"], 0);
        send(0);
        let numbers = shown.lock().unwrap().clone();
        assert_eq!(numbers["1@lid"], first["1@lid"]);
        assert!(numbers["2@lid"] > first["2@lid"]);
        assert!(said(&known).over.is_empty());
        let size = |who: &str| picture::take(numbers[who], &mut []);
        assert_eq!((size("1@lid"), size("2@lid")), ((320, 180), (90, 160)));
        // Nothing comes for a while: gone, but not a screen that is shared,
        // on which nothing may happen for long.
        said(&known).still.insert(numbers["1@lid"]);
        std::thread::sleep(GONE + Duration::from_millis(500));
        assert_eq!((size("1@lid"), size("2@lid")), ((320, 180), (0, 0)));
        said(&known).still.clear();
        std::thread::sleep(GONE + Duration::from_millis(500));
        assert!(shown.lock().unwrap().values().all(|number| *number == 0));
        // The call is over: so are all of them, and nothing is left.
        give.close();
        runtime.block_on(task).unwrap();
        std::thread::sleep(Duration::from_millis(100));
        assert_eq!((size("1@lid"), size("2@lid")), ((0, 0), (0, 0)));
    }

    #[test]
    fn everyone_is_asked_at_once_and_then_not_for_a_while() {
        let (asked, start) = (Mutex::new(None), Instant::now());
        let due = |tenths| is_due(&asked, start + Duration::from_millis(100) * tenths);
        assert!(due(0) && !due(1) && !due(19) && due(20) && !due(21));
    }

    #[test]
    fn a_camera_turned_off_or_paused_is_not_shown() {
        let (pieces, _waiting) = async_channel::bounded(1);
        let screen = Screen {
            pieces,
            call: Arc::default(),
            off: Arc::default(),
            said: Arc::default(),
            health: Health::default(),
        };
        for (state, off) in [
            (VideoState::Stopped, true),
            (VideoState::Enabled, false),
            (VideoState::Paused, true),
            (VideoState::UpgradeAccept, false),
            (VideoState::UpgradeRequestV2, false),
            (VideoState::Disabled, true),
            // Asking isn't on yet: that comes once it is accepted.
            (VideoState::UpgradeRequestV2, true),
        ] {
            screen.camera_is(state);
            assert_eq!(screen.off.load(Ordering::Relaxed), off, "{state:?}");
        }
    }
}
