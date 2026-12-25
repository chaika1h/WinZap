//! Whether a video call goes well and, when it doesn't, why: for its window
//! to say. Both pictures tell of it: ours by whether it leaves and arrives
//! ([`super::call_camera`]), theirs by whether it goes on
//! ([`super::call_video`]). A hitch isn't told, only what goes on for a while
//! or made our picture small.

use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

/// Trouble again and again for this long is told.
const LONG: Duration = Duration::from_secs(3);
/// None for this long: it is over, and no longer told.
const OVER: Duration = Duration::from_secs(6);
/// Their picture stood still this long.
const STILL: Duration = Duration::from_secs(1);
/// Nothing of it for longer, not even broken: it isn't the line, they stopped
/// without saying so.
const STOPPED: Duration = Duration::from_secs(15);
/// What they said of ours holds for this long: it comes about every second
/// and a half.
const HOLDS: Duration = Duration::from_secs(5);

/// Lost out of 256, as each side reports it of the other's: past the first
/// it isn't fine, past the second it is trouble (what mends a picture makes
/// up for less).
pub(super) const SOME_LOST: u8 = 6;
pub(super) const MUCH_LOST: u8 = 20;

/// Why it doesn't go well.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum Why {
    /// What we send doesn't even leave: it is our own connection.
    Ours,
    /// Lost between us, on whoever's side.
    Between,
    /// Theirs comes badly while ours arrives: most likely their connection.
    Theirs,
    /// This computer doesn't make our picture fast enough.
    Computer,
}

impl Why {
    /// As the window knows it.
    pub fn name(why: Option<Self>) -> &'static str {
        match why {
            None => "",
            Some(Self::Ours) => "ours",
            Some(Self::Between) => "between",
            Some(Self::Theirs) => "theirs",
            Some(Self::Computer) => "computer",
        }
    }
}

/// One kind of trouble, from its first sign to its last.
#[derive(Clone, Copy, Default)]
struct Trouble {
    since: Option<Instant>,
    last: Option<Instant>,
    /// Told without waiting whether it goes on.
    at_once: bool,
}

impl Trouble {
    fn again(&mut self, at_once: bool, now: Instant) {
        if !self.goes_on(now) {
            *self = Self {
                since: Some(now),
                ..Self::default()
            };
        }
        self.at_once |= at_once;
        self.last = Some(now);
    }

    fn goes_on(&self, now: Instant) -> bool {
        self.last.is_some_and(|last| now < last + OVER)
    }

    fn is_told(&self, now: Instant) -> bool {
        self.goes_on(now)
            && (self.at_once
                || matches!((self.since, self.last), (Some(since), Some(last)) if last >= since + LONG))
    }
}

#[derive(Default)]
struct Signs {
    ours: Trouble,
    between: Trouble,
    theirs: Trouble,
    computer: Trouble,
    /// Their last frame; None while there is none to wait for.
    frame: Option<Instant>,
    /// The last that came of theirs, be it one that can't be shown.
    came: Option<Instant>,
    /// When they last said that what we send arrives.
    arrives: Option<Instant>,
}

impl Signs {
    fn why(&mut self, now: Instant) -> Option<Why> {
        if let Some(frame) = self.frame {
            if now >= self.came.unwrap_or(frame).max(frame) + STOPPED {
                self.frame = None;
            } else if now >= frame + STILL {
                self.theirs.again(false, now);
            }
        }
        // Said since theirs has trouble: before, it says nothing of whose it is.
        let arrives = self
            .arrives
            .is_some_and(|said| now < said + HOLDS && Some(said) >= self.theirs.since);
        if self.ours.is_told(now) {
            Some(Why::Ours)
        } else if self.between.is_told(now) {
            Some(Why::Between)
        } else if self.computer.is_told(now) {
            Some(Why::Computer)
        } else if self.theirs.is_told(now) {
            Some(if arrives { Why::Theirs } else { Why::Between })
        } else {
            None
        }
    }
}

/// How a call goes, as its parts tell it.
#[derive(Clone, Default)]
pub(super) struct Health(Arc<Mutex<Signs>>);

impl Health {
    fn signs(&self) -> MutexGuard<'_, Signs> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Our picture had trouble; `smaller`: so that it is a small one now,
    /// which is told at once.
    pub fn trouble(&self, why: Why, smaller: bool, now: Instant) {
        let mut signs = self.signs();
        match why {
            Why::Ours => &mut signs.ours,
            Why::Between => &mut signs.between,
            Why::Theirs => &mut signs.theirs,
            Why::Computer => &mut signs.computer,
        }
        .again(smaller, now);
    }

    /// Their word on how much of ours, sound or picture, was lost.
    pub fn reported(&self, lost: u8, now: Instant) {
        if lost >= MUCH_LOST {
            self.trouble(Why::Between, false, now);
        } else if lost < SOME_LOST {
            self.signs().arrives = Some(now);
        }
    }

    /// A frame of theirs is there.
    pub fn frame(&self, now: Instant) {
        self.signs().frame = Some(now);
    }

    /// Some of theirs was lost and nothing mended it. While their picture only
    /// begins that is as it should be.
    pub fn frame_lost(&self, now: Instant) {
        let mut signs = self.signs();
        if signs.frame.is_some() {
            signs.came = Some(now);
            signs.theirs.again(false, now);
        }
    }

    /// Theirs isn't there to wait for: their camera is off, or nobody looks.
    pub fn no_frames(&self) {
        let mut signs = self.signs();
        signs.frame = None;
        signs.theirs = Trouble::default();
    }

    /// Why it doesn't go well now; None when it does. To be asked again and
    /// again, for a picture that stands still says nothing by itself.
    pub fn why(&self, now: Instant) -> Option<Why> {
        self.signs().why(now)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A call's health, asked every tenth of a second as the call does.
    struct Call {
        health: Health,
        start: Instant,
        tenths: u32,
    }

    impl Call {
        fn new() -> Self {
            Self {
                health: Health::default(),
                start: Instant::now(),
                tenths: 0,
            }
        }

        fn now(&self) -> Instant {
            self.start + Duration::from_millis(100) * self.tenths
        }

        /// For so many seconds, with `each` told every tenth: what is said
        /// at the end, and the tenth anything was first said at.
        fn goes(
            &mut self,
            seconds: u32,
            each: impl Fn(&Health, Instant, u32),
        ) -> (Option<Why>, Option<u32>) {
            let (began, mut first) = (self.tenths, None);
            loop {
                each(&self.health, self.now(), self.tenths);
                let why = self.health.why(self.now());
                if why.is_some() {
                    first.get_or_insert(self.tenths - began);
                }
                if self.tenths == began + seconds * 10 {
                    return (why, first);
                }
                self.tenths += 1;
            }
        }
    }

    fn all_well(health: &Health, now: Instant, tenth: u32) {
        health.frame(now);
        if tenth % 20 == 0 {
            health.reported(0, now);
        }
    }

    #[test]
    fn nothing_is_said_while_it_goes_well_or_only_hitches() {
        let mut call = Call::new();
        assert_eq!(call.goes(20, all_well), (None, None));
        // Each kind once, and their picture still for two seconds.
        let now = call.now();
        call.health.trouble(Why::Ours, false, now);
        call.health.trouble(Why::Computer, false, now);
        call.health.reported(MUCH_LOST, now);
        call.health.frame_lost(now);
        assert_eq!(call.goes(2, |_, _, _| {}), (None, None));
        assert_eq!(call.goes(20, all_well), (None, None));
    }

    #[test]
    fn it_says_whose_connection_is_weak() {
        let mut call = Call::new();
        call.goes(5, all_well);
        // Ours arrives, theirs stands still: theirs. A second to be still,
        // and three to go on so.
        let still = |health: &Health, now: Instant, tenth: u32| {
            if tenth % 20 == 0 {
                health.reported(0, now);
            }
        };
        let (why, first) = call.goes(6, still);
        assert_eq!(why, Some(Why::Theirs));
        assert!((40..=42).contains(&first.unwrap()), "{first:?}");
        // It goes on: said a while longer, then not.
        assert_eq!(call.goes(4, all_well).0, Some(Why::Theirs));
        assert_eq!(call.goes(4, all_well).0, None);
        // Without their word on ours since, it isn't known whose: ours may
        // be gone altogether, and is never said to be theirs.
        call.goes(3, all_well);
        for _ in 0..12 {
            assert_ne!(call.goes(1, |_, _, _| {}).0, Some(Why::Theirs));
        }
        assert_eq!(call.health.why(call.now()), Some(Why::Between));
        call.goes(10, all_well);
        // Much of ours lost, again and again: between us.
        let lost = |health: &Health, now: Instant, tenth: u32| {
            health.frame(now);
            if tenth % 50 == 0 {
                health.reported(MUCH_LOST, now);
            }
        };
        assert_eq!(call.goes(10, lost).0, Some(Why::Between));
        // What doesn't leave this computer is our own, whatever else is lost.
        let stuck = |health: &Health, now: Instant, tenth: u32| {
            lost(health, now, tenth);
            health.trouble(Why::Ours, false, now);
        };
        assert_eq!(call.goes(4, stuck).0, Some(Why::Ours));
    }

    #[test]
    fn a_picture_made_small_is_told_at_once() {
        let mut call = Call::new();
        call.goes(5, all_well);
        call.health.trouble(Why::Computer, true, call.now());
        assert_eq!(call.goes(5, all_well), (Some(Why::Computer), Some(0)));
        assert_eq!(call.goes(2, all_well).0, None);
    }

    #[test]
    fn a_camera_turned_off_is_not_a_weak_connection() {
        let mut call = Call::new();
        call.goes(5, all_well);
        call.goes(3, |_, _, _| {});
        call.health.no_frames();
        assert_eq!(call.goes(20, |_, _, _| {}), (None, None));
        // Nor is one that begins, till its first frame that stands alone.
        let begins = |health: &Health, now: Instant, _: u32| health.frame_lost(now);
        assert_eq!(call.goes(5, begins), (None, None));
        // One that stopped without a word is, but not for ever.
        call.goes(1, all_well);
        assert_eq!(call.goes(6, |_, _, _| {}).0, Some(Why::Between));
        assert_eq!(call.goes(16, |_, _, _| {}).0, None);
        // One that comes, but broken, is for as long as it does.
        let broken = |health: &Health, now: Instant, tenth: u32| {
            health.frame_lost(now);
            if tenth % 20 == 0 {
                health.reported(0, now);
            }
        };
        call.goes(10, all_well);
        for _ in 0..8 {
            assert_eq!(call.goes(5, broken).0, Some(Why::Theirs));
        }
        assert_eq!(call.goes(10, all_well).0, None);
    }
}
