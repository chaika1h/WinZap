//! Which way up the other side's picture is, without the moments that aren't.
//!
//! Each frame says how it is turned, but a phone leaves that off some frames,
//! and then its last announcement speaks for them, which can be another way.
//! Right after one, a few frames came turned on their side between frames that
//! weren't. So another turn has to last before the picture follows it; till
//! then the last frame stands, which nobody sees while a phone is being turned.

use std::time::{Duration, Instant};

/// How long another turn has to last to be believed.
const LASTS: Duration = Duration::from_millis(250);

/// The turn the picture has, and the one that may follow it.
#[derive(Default)]
pub(crate) struct Upright {
    now: Option<(u8, Instant)>,
    maybe: Option<(u8, Instant)>,
    /// Turns that came to nothing, and the frames they had.
    moments: u32,
    frames: u32,
    of_this: u32,
}

impl Upright {
    /// Whether a frame turned like this, come at `at`, is to be drawn.
    pub fn follows(&mut self, turns: u8, at: Instant) -> bool {
        let Some((now, since)) = self.now else {
            self.now = Some((turns, at));
            return true;
        };
        if turns == now {
            if self.maybe.take().is_some() {
                self.moments += 1;
                self.frames += self.of_this;
            }
            return true;
        }
        let first = match self.maybe {
            Some((maybe, first)) if maybe == turns => first,
            _ => {
                self.of_this = 0;
                self.maybe = Some((turns, at));
                at
            }
        };
        self.of_this += 1;
        // One that has only just begun was no more certain than this one: at
        // the start of a call, the announcement before the first frame's own.
        if first.duration_since(since) < LASTS || at.duration_since(first) >= LASTS {
            self.now = Some((turns, first));
            self.maybe = None;
            return true;
        }
        false
    }

    /// Frames were left out: the next one begins anew.
    pub fn begins_anew(&mut self) {
        self.now = None;
        self.maybe = None;
    }

    /// How many turns came to nothing since this was last asked, and how many
    /// frames they had.
    pub fn moments(&mut self) -> (u32, u32) {
        (
            std::mem::take(&mut self.moments),
            std::mem::take(&mut self.frames),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Frames 40 ms apart, each letter how one is turned: which are drawn.
    fn drawn(upright: &mut Upright, from: Instant, turns: &str) -> String {
        turns
            .bytes()
            .zip(0u32..)
            .map(|(turn, frame)| {
                let at = from + Duration::from_millis(40) * frame;
                if upright.follows(turn - b'0', at) {
                    turn as char
                } else {
                    '-'
                }
            })
            .collect()
    }

    #[test]
    fn a_moment_on_its_side_is_not_drawn() {
        let mut upright = Upright::default();
        assert_eq!(
            drawn(&mut upright, Instant::now(), "3333333310033333113333"),
            "33333333---33333--3333"
        );
        // One of them was two, one after the other, with no way back between.
        assert_eq!(upright.moments(), (2, 4));
        assert_eq!(upright.moments(), (0, 0));
    }

    #[test]
    fn a_phone_turned_is_followed() {
        let mut upright = Upright::default();
        assert_eq!(
            drawn(
                &mut upright,
                Instant::now(),
                "33333333000000000033333333333"
            ),
            "33333333-------000-------3333"
        );
        assert_eq!(upright.moments(), (0, 0));
    }

    #[test]
    fn what_begins_is_followed_at_once() {
        let mut upright = Upright::default();
        let began = Instant::now();
        // The first frame turned as announced, the next as it says itself.
        assert_eq!(drawn(&mut upright, began, "1333333333"), "1333333333");
        // The camera was off meanwhile.
        upright.begins_anew();
        let again = began + Duration::from_secs(5);
        assert_eq!(drawn(&mut upright, again, "0000"), "0000");
    }
}
