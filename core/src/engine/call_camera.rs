//! What the other side of a video call sees of us: our camera's frames, or
//! our screen's in their place ([`crate::camera`]), on a thread of their own,
//! from the app to the pieces the library sends. How large they are goes by
//! what the way there bears: a camera's begins in the middle, grows while all
//! of it arrives, and shrinks as soon as some doesn't. A group sees it
//! smaller: everyone in it takes in everyone else's. A screen is there to be
//! read, and takes far less: it begins as large as it gets.

use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::{Duration, Instant};

use whatsapp_rust::CallError;
use whatsapp_rust::client::Client;
use whatsapp_rust::voip::{CallHandle, ScreenShareState, TimedVideoFrame, VideoSource};
use whatsapp_rust::wacore::stanza::group_call::build_screen_share;
use whatsapp_rust::wacore::time::Instant as MediaInstant;

use super::call_health::{Health, MUCH_LOST, SOME_LOST, Why};
use super::call_video::Screen;
use crate::camera::{self, Encoder, Frame, Make};

/// How one of the two is sent.
struct Kind {
    screen: bool,
    /// Frames a second.
    rate: u32,
    /// The sizes a picture is sent at, from the best to what a poor line
    /// bears.
    sizes: [(usize, usize); 4],
    /// Where a call begins.
    first: usize,
    /// The largest for a [`FEW`] others in a group, and for more.
    few: usize,
    many: usize,
    /// From this size on, that they ask for one frame after another says
    /// nothing of its size.
    sure: usize,
}

/// As fast as WhatsApp's own at its best. It begins seen well at once, and
/// rarely too much.
static CAMERA: Kind = Kind {
    screen: false,
    rate: 20,
    sizes: [(1280, 720), (960, 540), (640, 360), (480, 270)],
    first: 1,
    few: 1,
    many: 2,
    sure: 0,
};

static SCREEN: Kind = Kind {
    screen: true,
    rate: 15,
    sizes: [(1920, 1080), (1600, 900), (1280, 720), (960, 540)],
    first: 0,
    few: 0,
    many: 1,
    // Every phone reads this large.
    sure: 2,
};

impl Kind {
    fn step(&self) -> Duration {
        Duration::from_secs(1) / self.rate
    }

    /// The largest there is to be with so many others in a group's call; 0
    /// for a person's.
    fn best(&self, others: usize) -> usize {
        match others {
            0 => 0,
            1..=FEW => self.few,
            _ => self.many,
        }
    }
}

/// A frame may come this much before its turn: a camera isn't a clock.
const EARLY: Duration = Duration::from_millis(6);
/// Pieces that may wait for the library. With this many the way is blocked:
/// the next frame is left out before it is made, as none can be after (the
/// ones that follow are told by it).
const WAITING: usize = 2;
/// So many frames in a row that can't be made into a picture: none will be.
const HOPELESS: u32 = 5;
/// How often the log says how it goes.
const SAID: Duration = Duration::from_secs(30);

/// So many others in a group are few.
const FEW: usize = 3;
/// In a group each of them asks for a frame that stands alone: one is made
/// for all who did in this long.
const ALONE_APART: Duration = Duration::from_millis(500);
/// All arrived for this long: a size larger.
const CALM: Duration = Duration::from_secs(8);
/// After a larger one that didn't hold, twice as long each time, to this.
const LONGEST_CALM: Duration = Duration::from_secs(64);
/// What is lost shows a while after its cause: a smaller size is given this
/// long before one smaller yet.
const SETTLING: Duration = Duration::from_secs(2);
/// Asked for a frame that stands alone this often, each time within so long
/// of the last: what they get is too large for them.
const TOO_OFTEN: u32 = 4;
const ASKED_AGAIN: Duration = Duration::from_secs(5);

/// Which size it is sent at now.
struct Quality {
    kind: &'static Kind,
    size: usize,
    /// The largest there is to be: a group's is smaller.
    best: usize,
    /// Since when nothing went wrong at this size.
    calm: Instant,
    /// How long it is to stay calm before it grows.
    patience: Duration,
    changed: Instant,
    /// The last change was to a larger one.
    grew: bool,
    /// When they last asked for a frame that stands alone, and how often one
    /// after the other.
    asked: Option<Instant>,
    asks: u32,
}

impl Quality {
    fn new(kind: &'static Kind, best: usize, now: Instant) -> Self {
        Self {
            kind,
            size: kind.first.max(best),
            best,
            calm: now,
            patience: CALM,
            changed: now,
            grew: false,
            asked: None,
            asks: 0,
        }
    }

    /// The other side's word on what reached it. Whether it is smaller now.
    fn reported(&mut self, lost: u8, now: Instant) -> bool {
        if lost >= MUCH_LOST {
            return self.trouble(now);
        }
        if lost >= SOME_LOST {
            self.calm = now;
        }
        false
    }

    /// They asked for a frame that stands alone. One who can't read any that
    /// large, or never gets one whole, asks and asks. Whether it is smaller
    /// now.
    fn asked(&mut self, now: Instant) -> bool {
        if self.size >= self.kind.sure {
            return false;
        }
        // Several of a group at once are one.
        if self.asked.is_some_and(|last| now < last + ALONE_APART) {
            return false;
        }
        let again = self.asked.is_some_and(|last| now < last + ASKED_AGAIN);
        self.asks = if again { self.asks + 1 } else { 1 };
        self.asked = Some(now);
        if self.asks < TOO_OFTEN {
            return false;
        }
        self.asks = 0;
        self.trouble(now)
    }

    /// Too much for the way, or for this computer. Whether it is smaller now.
    fn trouble(&mut self, now: Instant) -> bool {
        self.calm = now;
        if self.size + 1 >= self.kind.sizes.len() || now < self.changed + SETTLING {
            return false;
        }
        if self.grew {
            // To a size that doesn't hold: longer till the next try.
            self.patience = (self.patience * 2).min(LONGEST_CALM);
        }
        self.size += 1;
        self.changed = now;
        self.grew = false;
        true
    }

    /// There is no need for a larger one than `best` (from now on).
    fn at_best(&mut self, best: usize, now: Instant) {
        self.best = best;
        if self.size < best {
            self.size = best;
            self.calm = now;
            self.changed = now;
            self.grew = false;
        }
    }

    /// Smaller than it has to be: that is seen.
    fn is_small(&self) -> bool {
        self.size > self.kind.first.max(self.best)
    }

    /// The size for the next frame.
    fn now(&mut self, now: Instant) -> usize {
        if self.size > self.best && now >= self.calm + self.patience {
            if self.grew {
                // The last time it grew held.
                self.patience = CALM;
            }
            self.size -= 1;
            self.calm = now;
            self.changed = now;
            self.grew = true;
        }
        self.size
    }
}

/// Which of the frames are sent: as many a second as are meant to, of however
/// many come, evenly.
struct Turns {
    next: Option<Instant>,
}

impl Turns {
    fn is_due(&mut self, at: Instant, step: Duration) -> bool {
        let next = self.next.unwrap_or(at);
        if at + EARLY < next {
            return false;
        }
        // Behind (few came for a while): it goes on from here.
        self.next = Some((next + step).max(at));
        true
    }
}

/// Our camera, or our screen in its place, as the library asks a call's for
/// its picture.
#[derive(Clone)]
pub(super) struct Camera {
    frames: async_channel::Receiver<TimedVideoFrame>,
    state: Arc<State>,
}

struct State {
    /// The user has it on, or shares the screen.
    on: AtomicBool,
    /// It is the screen.
    shares: AtomicBool,
    /// The call is answered: what is sent gets somewhere.
    answered: AtomicBool,
    /// The library takes its frames: from the start, and not between
    /// [`Camera::settle`]'s off and on.
    taken: AtomicBool,
    over: AtomicBool,
    /// The next frame is to stand alone.
    alone: AtomicBool,
    /// How many others there are in a group's call; 0 in a person's.
    others: AtomicUsize,
    quality: Mutex<Quality>,
    /// Told of what goes wrong with it.
    health: Health,
    /// Whether they were last told it is on; a call is offered, and
    /// answered, with it on.
    told: AtomicBool,
    /// Whether they were last told it is the screen.
    told_shares: AtomicBool,
    /// Held while they are told.
    telling: tokio::sync::Mutex<()>,
}

impl VideoSource for Camera {
    /// Not asked for: ours come with their time.
    fn frames(&self) -> async_channel::Receiver<Vec<u8>> {
        async_channel::bounded(1).1
    }

    fn timed_frames(&self) -> Option<async_channel::Receiver<TimedVideoFrame>> {
        Some(self.frames.clone())
    }
}

impl Camera {
    /// Ready for a call; `failed` is told when its frames can't be made into
    /// a picture: it is off then, till it is turned on again.
    pub fn open(on: bool, health: Health, failed: impl Fn() + Send + 'static) -> Option<Self> {
        let (pieces, frames) = async_channel::bounded(WAITING);
        let state = Arc::new(State {
            on: AtomicBool::new(on),
            shares: AtomicBool::new(false),
            answered: AtomicBool::new(false),
            taken: AtomicBool::new(true),
            over: AtomicBool::new(false),
            alone: AtomicBool::new(false),
            others: AtomicUsize::new(0),
            quality: Mutex::new(Quality::new(&CAMERA, 0, Instant::now())),
            health,
            told: AtomicBool::new(true),
            told_shares: AtomicBool::new(false),
            telling: tokio::sync::Mutex::default(),
        });
        let its = state.clone();
        std::thread::Builder::new()
            .name("call camera".into())
            .spawn(move || send(&its, &pieces, failed))
            .inspect_err(|error| log::warn!("call: no thread for our picture: {error}"))
            .ok()?;
        camera::want(true);
        Some(Self { frames, state })
    }

    /// The call is over: its thread ends, whoever still holds the camera.
    pub fn close(&self) {
        self.state.over.store(true, Ordering::Relaxed);
        camera::want(false);
    }

    /// A group's call, with so many others in it now.
    pub fn among(&self, others: usize) {
        let others = others.max(1);
        self.state.others.store(others, Ordering::Relaxed);
        let mut quality = self.quality();
        let best = quality.kind.best(others);
        quality.at_best(best, Instant::now());
    }

    /// Whether the user has it on, or shares the screen.
    pub fn is_on(&self) -> bool {
        self.state.on.load(Ordering::Relaxed)
    }

    /// A voice call is to become a video call: nothing is made till it is.
    pub fn waits(&self) {
        self.state.taken.store(false, Ordering::Relaxed);
    }

    /// It is one now, and they were told of our camera as on.
    pub fn begins(&self) {
        self.state.told.store(true, Ordering::Relaxed);
        self.state.answered.store(true, Ordering::Relaxed);
        self.begin_again();
        self.state.taken.store(true, Ordering::Relaxed);
    }

    /// It isn't, or no longer: the library let go of our camera.
    pub fn ends(&self) {
        self.state.taken.store(false, Ordering::Relaxed);
        self.show(&CAMERA, false);
        self.state.told.store(false, Ordering::Relaxed);
        self.state.told_shares.store(false, Ordering::Relaxed);
    }

    /// The user turned it on, or off; the screen is no longer shared.
    pub fn turn(&self, on: bool) {
        self.show(&CAMERA, on);
        self.begin_again();
    }

    /// The user shares the screen, in place of the camera; or nothing any
    /// more.
    pub fn share(&self, on: bool) {
        self.show(if on { &SCREEN } else { &CAMERA }, on);
        self.begin_again();
    }

    /// Whether what is sent is the screen.
    pub fn shares(&self) -> bool {
        self.state.shares.load(Ordering::Relaxed)
    }

    fn show(&self, kind: &'static Kind, on: bool) {
        let mut quality = self.quality();
        if quality.kind.screen != kind.screen {
            let best = kind.best(self.state.others.load(Ordering::Relaxed));
            *quality = Quality::new(kind, best, Instant::now());
        }
        self.state.shares.store(kind.screen, Ordering::Relaxed);
        self.state.on.store(on, Ordering::Relaxed);
    }

    /// The call is answered: its picture begins.
    pub fn answered(&self) {
        if !self.state.answered.swap(true, Ordering::Relaxed) {
            self.begin_again();
        }
    }

    /// What waited is from before; the next frame is the first they see.
    fn begin_again(&self) {
        while self.frames.try_recv().is_ok() {}
        self.state.alone.store(true, Ordering::Relaxed);
        let mut quality = self.quality();
        let now = Instant::now();
        quality.calm = now;
        quality.changed = now;
    }

    /// Tells the other side whether it is on, and whether it is the screen,
    /// if they don't know yet, and lets the library have its frames, or no
    /// longer.
    pub async fn settle(
        &self,
        call: &CallHandle,
        screen: &Screen,
        client: &Client,
    ) -> Result<(), CallError> {
        let _telling = self.state.telling.lock().await;
        loop {
            let on = self.state.on.load(Ordering::Relaxed);
            let shares = on && self.shares();
            let told = self.state.told.load(Ordering::Relaxed);
            let told_shares = self.state.told_shares.load(Ordering::Relaxed);
            if told == on && told_shares == shares {
                return Ok(());
            }
            // The screen only while there is a picture: said after it begins,
            // and before it ends.
            if told_shares != shares && (told_shares || told) {
                if let Err(error) = tell_shares(call, client, shares).await {
                    // They see it all the same, as they would a camera.
                    log::warn!("call: our screen not said to be shared: {error}");
                }
                log::info!(
                    "our screen: {}",
                    if shares { "shared" } else { "not shared" }
                );
                self.state.told_shares.store(shares, Ordering::Relaxed);
                self.alone_needed();
                continue;
            }
            if on {
                call.resume_video(self.clone(), screen.clone()).await?;
                self.begin_again();
                self.state.taken.store(true, Ordering::Relaxed);
            } else {
                self.state.taken.store(false, Ordering::Relaxed);
                if let Err(error) = call.stop_video().await {
                    // It is off all the same: nothing of ours is sent.
                    log::warn!("call: our camera not said to be off: {error}");
                }
            }
            log::info!("our picture: {}", if on { "on" } else { "off" });
            self.state.told.store(on, Ordering::Relaxed);
        }
    }

    /// What was told already, once more, for somebody who came only now; they
    /// can't see it without a frame that stands alone either.
    pub async fn tell_again(&self, call: &CallHandle, client: &Client) {
        let _telling = self.state.telling.lock().await;
        if !self.state.told.load(Ordering::Relaxed) {
            return;
        }
        if let Err(error) = call.announce_video_enabled().await {
            log::warn!("call: our camera not said to be on again: {error}");
        }
        if self.state.told_shares.load(Ordering::Relaxed)
            && let Err(error) = tell_shares(call, client, true).await
        {
            log::warn!("call: our screen not said to be shared again: {error}");
        }
        self.alone_needed();
    }

    fn quality(&self) -> std::sync::MutexGuard<'_, Quality> {
        self.state.quality()
    }

    /// The next frame is to stand alone.
    fn alone_needed(&self) {
        self.state.alone.store(true, Ordering::Relaxed);
    }

    /// They can't see it without a frame that stands alone.
    pub fn alone_asked(&self) {
        self.alone_needed();
        let now = Instant::now();
        let smaller = self.quality().asked(now);
        if smaller {
            self.state.told(Why::Between, smaller, now);
        }
    }

    /// How much of what we sent was lost on its way (out of 256).
    pub fn lost(&self, lost: u8) {
        let now = Instant::now();
        let smaller = self.quality().reported(lost, now);
        if lost >= MUCH_LOST {
            self.state.told(Why::Between, smaller, now);
        }
    }

    /// Frames didn't even leave: what follows can't be told by them.
    pub fn dropped(&self) {
        self.state.trouble(Why::Ours, Instant::now());
        self.alone_needed();
    }
}

impl State {
    fn trouble(&self, why: Why, now: Instant) {
        let smaller = self.quality().trouble(now);
        self.told(why, smaller, now);
    }

    /// Trouble for the window to tell of: at once when it made the picture
    /// smaller than a call begins with, which is seen.
    fn told(&self, why: Why, smaller: bool, now: Instant) {
        if smaller {
            log::info!("our picture gets smaller: {why:?}");
        }
        let small = self.quality().is_small();
        self.health.trouble(why, smaller && small, now);
    }

    /// Whether the next frame is to stand alone; the last did at `last`.
    fn takes_alone(&self, last: Option<Instant>, now: Instant) -> bool {
        let group = self.others.load(Ordering::Relaxed) > 1;
        if group && last.is_some_and(|last| now < last + ALONE_APART) {
            return false;
        }
        self.alone.swap(false, Ordering::Relaxed)
    }

    fn quality(&self) -> std::sync::MutexGuard<'_, Quality> {
        self.quality.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

/// Tells the others that our picture is our screen from now on, or no longer.
/// They see it whole then, not cut to fill its place. The library says so to a
/// group; a person is told with the same words here, as their phone tells us.
async fn tell_shares(call: &CallHandle, client: &Client, shares: bool) -> Result<(), CallError> {
    if call.group_state().is_some() {
        return if shares {
            call.start_screen_share(None).await
        } else {
            call.stop_screen_share().await
        };
    }
    let state = if shares {
        ScreenShareState::Started
    } else {
        ScreenShareState::Stopped
    };
    let told = build_screen_share(
        call.call_id(),
        &call.peer_jid(),
        call.call_creator(),
        &client.generate_message_id().to_string(),
        state,
        None,
    )
    .map_err(|error| CallError::Response(error.to_string()))?;
    Ok(client.send_node(told).await?)
}

/// Makes our frames pieces of a picture as they come, till the call is over.
fn send(state: &State, pieces: &async_channel::Sender<TimedVideoFrame>, failed: impl Fn()) {
    let began = Instant::now();
    let mut frame = Frame::default();
    let mut encoder = Encoder::default();
    let mut turns = Turns { next: None };
    let mut so_far = SoFar::default();
    let mut blocked = 0;
    let mut not_made = 0;
    let mut stood_alone = None;
    let mut before = began;
    while camera::next(&mut frame, || state.over.load(Ordering::Relaxed)) {
        let Some(at) = frame.at else {
            continue;
        };
        // Another camera may say its frames are older: never back in time.
        let at = at.max(before + Duration::from_millis(1));
        before = at;
        if !state.on.load(Ordering::Relaxed)
            || !state.answered.load(Ordering::Relaxed)
            || !state.taken.load(Ordering::Relaxed)
            // The other of the two is on its way out, or not in yet.
            || state.shares.load(Ordering::Relaxed) != frame.screen
        {
            continue;
        }
        let kind = if frame.screen { &SCREEN } else { &CAMERA };
        if !turns.is_due(at, kind.step()) {
            continue;
        }
        if pieces.is_full() {
            so_far.blocked += 1;
            blocked += 1;
            // Not a hitch: a quarter of a second's.
            if blocked >= kind.rate / 4 {
                blocked = 0;
                state.trouble(Why::Ours, at);
            }
            continue;
        }
        blocked = 0;
        let (long, short) = {
            let mut quality = state.quality();
            let size = quality.now(at);
            quality.kind.sizes[size]
        };
        let (width, height) = camera::fitted(frame.width, frame.height, long, short);
        let make = Make {
            width,
            height,
            rate: kind.rate,
            screen: kind.screen,
        };
        let alone = state.takes_alone(stood_alone, at);
        let since = at.duration_since(began);
        let started = Instant::now();
        let piece = match encoder.next(&frame, make, since, alone) {
            Ok(piece) => piece,
            Err(error) => {
                // A new encoder for the next one, which stands alone then.
                encoder = Encoder::default();
                state.alone.store(true, Ordering::Relaxed);
                not_made += 1;
                if not_made == 1 || not_made == HOPELESS {
                    log::warn!("call: our picture can't be made ({not_made}): {error}");
                }
                if not_made == HOPELESS {
                    not_made = 0;
                    state.on.store(false, Ordering::Relaxed);
                    failed();
                }
                continue;
            }
        };
        not_made = 0;
        let took = started.elapsed();
        so_far.count((width, height), took, at.elapsed(), piece.as_ref());
        if so_far.is_slow(kind.step()) {
            state.trouble(Why::Computer, at);
        }
        let Some(piece) = piece else {
            // Left out: the one asked for is still to come.
            if alone {
                state.alone.store(true, Ordering::Relaxed);
            }
            continue;
        };
        // Turned off, or to the other, while it was made.
        if !state.on.load(Ordering::Relaxed) || state.shares.load(Ordering::Relaxed) != frame.screen
        {
            state.alone.store(true, Ordering::Relaxed);
            continue;
        }
        if piece.alone {
            stood_alone = Some(at);
        }
        // On the clock pictures are timed by: 90 000 a second, around and around.
        let timestamp = (since.as_micros() * 9 / 100) as u32;
        let piece = TimedVideoFrame::builder()
            .data(piece.data)
            .timestamp(timestamp)
            // Its pieces leave spread out: with this their phone knows how
            // long each waited here, and doesn't take it for a poor line,
            // which it would hold the picture back for.
            .captured_at(MediaInstant::now() - at.elapsed())
            .build();
        // There is room, and the library holds its end only while it takes them.
        let _ = pieces.try_send(piece);
    }
    so_far.say();
}

/// How it goes, for the log.
#[derive(Default)]
struct SoFar {
    since: Option<Instant>,
    size: (usize, usize),
    frames: u32,
    alone: u32,
    left_out: u32,
    blocked: u32,
    bytes: usize,
    took: Duration,
    slowest: Duration,
    /// From when they were taken till they are handed on.
    age: Duration,
    oldest: Duration,
    /// The bytes of the largest frame.
    largest: usize,
    /// How long one takes, lately, in milliseconds.
    lately: f32,
}

impl SoFar {
    fn count(
        &mut self,
        size: (usize, usize),
        took: Duration,
        age: Duration,
        piece: Option<&camera::Piece>,
    ) {
        let since = *self.since.get_or_insert_with(Instant::now);
        if self.size != size {
            self.size = size;
            self.lately = 0.0;
            log::info!("our picture: {}x{}", size.0, size.1);
        }
        self.took += took;
        self.age += age;
        self.oldest = self.oldest.max(age);
        self.slowest = self.slowest.max(took);
        self.lately += (took.as_secs_f32() * 1000.0 - self.lately) / 20.0;
        match piece {
            Some(piece) => {
                self.frames += 1;
                self.alone += u32::from(piece.alone);
                self.bytes += piece.data.len();
                self.largest = self.largest.max(piece.data.len());
            }
            None => self.left_out += 1,
        }
        if since.elapsed() >= SAID {
            self.say();
        }
    }

    /// Most of a frame's time goes to making it: too large for this computer.
    fn is_slow(&self, step: Duration) -> bool {
        self.lately > step.as_secs_f32() * 1000.0 * 0.7
    }

    fn say(&mut self) {
        let Some(since) = self.since.take() else {
            return;
        };
        let seconds = since.elapsed().as_secs_f32().max(0.001);
        let all = (self.frames + self.left_out).max(1);
        log::info!(
            "our picture: {}x{}, {} frames in {seconds:.0} s ({} alone, {} left out, {} not made: the way was full), {:.0} kbit/s, {:.1} ms each (slowest {:.1}), handed on {:.0} ms after they were taken (at most {:.0}), the largest {} kB",
            self.size.0,
            self.size.1,
            self.frames,
            self.alone,
            self.left_out,
            self.blocked,
            self.bytes as f32 * 8.0 / 1000.0 / seconds,
            self.took.as_secs_f32() * 1000.0 / all as f32,
            self.slowest.as_secs_f32() * 1000.0,
            self.age.as_secs_f32() * 1000.0 / all as f32,
            self.oldest.as_secs_f32() * 1000.0,
            self.largest / 1000
        );
        *self = Self {
            size: self.size,
            lately: self.lately,
            ..Self::default()
        };
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::camera::tests::quarters;
    use crate::picture::tests::{ALONE, colors};
    use crate::picture::{Decoder, Seen};

    fn after(start: Instant, seconds: f32) -> Instant {
        start + Duration::from_secs_f32(seconds)
    }

    #[test]
    fn it_grows_when_all_arrives_and_shrinks_when_not() {
        let start = Instant::now();
        let mut quality = Quality::new(&CAMERA, 0, start);
        assert_eq!(quality.now(after(start, 7.9)), 1);
        assert_eq!(quality.now(after(start, 8.0)), 0);
        // Some lost is mended; much isn't, and what is lost of the same
        // cause doesn't count twice.
        quality.reported(SOME_LOST, after(start, 20.0));
        assert_eq!(quality.now(after(start, 20.0)), 0);
        for (at, size) in [(21.0, 1), (22.0, 1), (23.5, 2), (26.0, 3), (40.0, 3)] {
            quality.reported(MUCH_LOST, after(start, at));
            assert_eq!(quality.now(after(start, at)), size, "at {at}");
        }
        // The larger one didn't hold: it takes longer now to try it.
        assert_eq!(quality.now(after(start, 55.9)), 3);
        assert_eq!(quality.now(after(start, 56.0)), 2);
        // That held, and the next is tried as soon as at first.
        assert_eq!(quality.now(after(start, 72.0)), 1);
        assert_eq!(quality.now(after(start, 80.0)), 0);
        // One that never holds is tried less and less.
        let mut at = 84.0;
        for patience in [16.0, 32.0, 64.0, 64.0] {
            quality.trouble(after(start, at));
            assert_eq!(quality.now(after(start, at + patience - 0.1)), 1);
            assert_eq!(quality.now(after(start, at + patience)), 0);
            at += patience + 3.0;
        }
    }

    #[test]
    fn a_group_sees_a_smaller_one() {
        let start = Instant::now();
        let (few, many) = (CAMERA.best(FEW), CAMERA.best(FEW + 1));
        let mut quality = Quality::new(&CAMERA, 0, start);
        quality.at_best(few, start);
        assert_eq!(quality.now(after(start, 100.0)), 1);
        // More come: smaller at once, which isn't trouble.
        quality.at_best(many, after(start, 100.0));
        assert_eq!(quality.now(after(start, 200.0)), 2);
        assert!(!quality.is_small());
        assert!(quality.trouble(after(start, 200.0)) && quality.is_small());
        assert_eq!(quality.now(after(start, 210.0)), 2);
        // Some leave: it grows again, as after any calm.
        quality.at_best(few, after(start, 210.0));
        assert_eq!(quality.now(after(start, 211.0)), 2);
        assert_eq!(quality.now(after(start, 230.0)), 1);
    }

    #[test]
    fn one_who_asks_and_asks_gets_a_smaller_screen() {
        let start = Instant::now();
        let asked = |quality: &mut Quality, at| quality.asked(after(start, at));
        let mut quality = Quality::new(&SCREEN, SCREEN.best(0), start);
        assert_eq!(quality.now(start), 0);
        // Now and then something is lost; several of a group ask at once.
        for at in [10.0, 17.0, 17.1, 17.2, 17.3, 24.0] {
            assert!(!asked(&mut quality, at), "at {at}");
        }
        for (at, smaller) in [
            (30.0, false),
            (31.0, false),
            (32.0, false),
            (33.0, true),
            (34.0, false),
            (35.0, false),
            (36.0, false),
            (37.0, true),
        ] {
            assert_eq!(asked(&mut quality, at), smaller, "at {at}");
        }
        // As large as any phone reads: it isn't that.
        for at in 38..60 {
            assert!(!asked(&mut quality, at as f32));
        }
        assert_eq!(SCREEN.sizes[quality.size], (1280, 720));
        // A camera's never gets smaller for it.
        let mut camera = Quality::new(&CAMERA, 0, start);
        assert!((0..30).all(|at| !asked(&mut camera, at as f32)));
    }

    #[test]
    fn a_group_that_asks_all_at_once_gets_one_that_stands_alone() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let camera = Camera::open(false, Health::default(), || ()).unwrap();
        let start = Instant::now();
        let takes = |last: Option<f32>, at| {
            camera.alone_asked();
            let last = last.map(|last| after(start, last));
            camera.state.takes_alone(last, after(start, at))
        };
        // A person has it each time.
        assert!(takes(None, 0.0) && takes(Some(0.0), 0.05));
        camera.among(5);
        assert!(takes(None, 0.0) && !takes(Some(0.0), 0.05) && takes(Some(0.0), 0.5));
        camera.close();
    }

    #[test]
    fn as_many_frames_go_as_are_meant_to() {
        for (kind, comes, goes) in [
            (&CAMERA, 60.0, 20),
            (&CAMERA, 30.0, 20),
            (&CAMERA, 25.0, 20),
            (&CAMERA, 20.0, 20),
            (&CAMERA, 15.0, 15),
            (&SCREEN, 60.0, 15),
            (&SCREEN, 15.0, 15),
            (&SCREEN, 4.0, 4),
        ] {
            let start = Instant::now();
            let mut turns = Turns { next: None };
            let mut gone = 0;
            for frame in 0..(comes * 10.0) as u32 {
                // Not on the dot: as a camera's.
                let late = f64::from(frame * 7 % 5) / 1000.0;
                let at = start + Duration::from_secs_f64(f64::from(frame) / comes + late);
                gone += u32::from(turns.is_due(at, kind.step()));
            }
            assert!(
                gone.abs_diff(goes * 10) <= 2,
                "{comes} a second: {gone} in ten"
            );
        }
    }

    #[test]
    fn they_see_us_while_it_is_on_and_the_call_answered() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let camera = Camera::open(true, Health::default(), || panic!("it can be made")).unwrap();
        let frames = camera.timed_frames().unwrap();
        let frame = quarters(1280, 720);
        let (light, chroma) = frame.pixels.split_at(1280 * 720);
        let show = || {
            crate::camera::give((light, 1280), (chroma, 1280), 1280, 720, Duration::ZERO);
            std::thread::sleep(Duration::from_millis(60));
        };
        let mut decoder = Decoder::new();
        // Still ringing.
        show();
        assert!(frames.is_empty());
        camera.answered();
        show();
        let first = frames.recv_blocking().unwrap();
        let seen = decoder.next(&first.data, true, 0, true);
        assert_eq!(seen, Seen::Frame(960, 540));
        assert_eq!(colors(), "rgbw");
        // Nobody takes them: two wait, and no more are made.
        for _ in 0..4 {
            show();
        }
        assert_eq!(frames.len(), WAITING);
        let (one, two) = (
            frames.recv_blocking().unwrap(),
            frames.recv_blocking().unwrap(),
        );
        // On time: 60 ms and more apart, at 90 000 a second.
        assert!(two.timestamp - one.timestamp >= 5400);
        for piece in [&one, &two] {
            let seen = decoder.next(&piece.data, false, 0, true);
            assert_eq!(seen, Seen::Frame(960, 540));
        }
        // The library is between two cameras: none are made for nobody.
        camera.state.taken.store(false, Ordering::Relaxed);
        show();
        assert!(frames.is_empty());
        camera.state.taken.store(true, Ordering::Relaxed);
        // Off, and on again: what waited is gone, and the next stands alone.
        show();
        camera.turn(false);
        assert!(frames.is_empty());
        show();
        assert!(frames.is_empty());
        camera.turn(true);
        show();
        let mut other = Decoder::new();
        let again = frames.recv_blocking().unwrap();
        let seen = other.next(&again.data, true, 0, true);
        assert_eq!(seen, Seen::Frame(960, 540));
        // A voice call that becomes a video call: only once they agreed.
        camera.ends();
        camera.turn(true);
        camera.waits();
        show();
        assert!(camera.is_on() && frames.is_empty());
        camera.begins();
        show();
        let first = frames.recv_blocking().unwrap();
        let seen = Decoder::new().next(&first.data, true, 0, true);
        assert_eq!(seen, Seen::Frame(960, 540));
        // Over: its thread lets go of its end.
        camera.close();
        assert!(frames.recv_blocking().is_err());
    }

    #[test]
    fn the_screen_goes_in_place_of_the_camera_and_back() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let camera = Camera::open(true, Health::default(), || panic!("it can be made")).unwrap();
        camera.answered();
        let frames = camera.timed_frames().unwrap();
        let ours = quarters(640, 360);
        let (light, chroma) = ours.pixels.split_at(640 * 360);
        let look = || {
            crate::camera::give((light, 640), (chroma, 640), 640, 360, Duration::ZERO);
            std::thread::sleep(Duration::from_millis(80));
        };
        // White above, black below, with something between its rows.
        let (width, height, stride) = (2560, 1440, 2560 * 4 + 16);
        let mut desk = vec![0; stride * height];
        desk[..stride * height / 2].fill(255);
        let draw = || {
            crate::camera::give_screen(&desk, stride, width, height);
            std::thread::sleep(Duration::from_millis(400));
        };
        let mut decoder = Decoder::new();
        // Encoding a screen takes a slow computer half a second.
        let mut seen = || {
            let until = Instant::now() + Duration::from_secs(20);
            let piece = loop {
                match frames.try_recv() {
                    Ok(piece) => break piece,
                    Err(_) if Instant::now() < until => {
                        std::thread::sleep(Duration::from_millis(5));
                    }
                    Err(error) => panic!("no frame came: {error}"),
                }
            };
            (decoder.next(&piece.data, true, 0, true), colors())
        };
        look();
        assert_eq!(seen().0, Seen::Frame(640, 360));
        // Not shared yet: it goes nowhere.
        draw();
        assert!(frames.is_empty());
        camera.share(true);
        assert!(camera.is_on() && camera.shares());
        // The camera takes a moment to close.
        look();
        assert!(frames.is_empty());
        draw();
        assert_eq!(seen(), (Seen::Frame(1920, 1080), "wwkk".to_owned()));
        // No longer, and nothing in its place till the camera is on again.
        camera.share(false);
        assert!(!camera.is_on() && !camera.shares());
        draw();
        look();
        assert!(frames.is_empty());
        camera.turn(true);
        look();
        assert_eq!(seen(), (Seen::Frame(640, 360), "rgbw".to_owned()));
        // Turning the camera on ends the sharing, too; so does the video's end.
        camera.share(true);
        camera.turn(true);
        assert!(camera.is_on() && !camera.shares());
        camera.share(true);
        camera.ends();
        assert!(!camera.is_on() && !camera.shares());
        camera.close();
    }

    #[test]
    fn frames_that_cant_be_sent_turn_it_off_till_it_is_turned_on_again() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let failed = Arc::new(Mutex::new(0));
        let told = failed.clone();
        let camera =
            Camera::open(true, Health::default(), move || *told.lock().unwrap() += 1).unwrap();
        camera.answered();
        let frames = camera.timed_frames().unwrap();
        let show = |width: usize, height: usize| {
            let frame = quarters(width, height);
            let (light, colors) = frame.pixels.split_at(width * height);
            crate::camera::give(
                (light, width),
                (colors, width),
                width,
                height,
                Duration::ZERO,
            );
            std::thread::sleep(Duration::from_millis(60));
        };
        // Far too flat for H.264.
        for _ in 1..HOPELESS {
            show(4096, 4);
        }
        // One that can be between them: nothing is wrong with it.
        show(640, 360);
        assert!(frames.recv_blocking().is_ok());
        for _ in 0..HOPELESS * 2 {
            assert!(camera.is_on() || *failed.lock().unwrap() == 1);
            show(4096, 4);
        }
        assert_eq!((camera.is_on(), *failed.lock().unwrap()), (false, 1));
        // Turned on again, with another camera, say.
        camera.turn(true);
        show(640, 360);
        let piece = frames.recv_blocking().unwrap();
        let seen = Decoder::new().next(&piece.data, true, 0, true);
        assert_eq!(seen, Seen::Frame(640, 360));
        camera.close();
    }
}
