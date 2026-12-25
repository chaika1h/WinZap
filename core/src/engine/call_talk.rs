//! Who of a group's call is speaking, for the frame round their tile: those
//! whose sound was loud enough a moment ago. Kept a little past each loud
//! piece, so that the frame doesn't go out between two words.

use std::collections::HashMap;
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use whatsapp_rust::Jid;

/// The loudness (0..=100, `call_audio::frame_level`) from which it is speech.
const LOUD: u8 = 5;
/// How long someone counts as speaking after what was last loud.
const HOLDS: Duration = Duration::from_millis(500);

/// When each was last loud; we are `None`.
#[derive(Default)]
pub(super) struct Talk(Mutex<HashMap<Option<Jid>, Instant>>);

/// Who speaks at a moment.
#[derive(Debug, Default, Clone, PartialEq, Eq)]
pub(super) struct Speaking {
    pub us: bool,
    pub people: Vec<Jid>,
}

impl Talk {
    /// A piece of someone's sound (of ours: `None`) was this loud.
    pub(super) fn heard(&self, who: Option<&Jid>, level: u8, now: Instant) {
        if level < LOUD {
            return;
        }
        let mut loud = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        match loud.get_mut(&who.cloned()) {
            Some(at) => *at = now,
            None => {
                loud.insert(who.cloned(), now);
            }
        }
    }

    /// Who speaks now, always in the same order.
    pub(super) fn speaking(&self, now: Instant) -> Speaking {
        let mut loud = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        loud.retain(|_, at| now < *at + HOLDS);
        let mut people: Vec<Jid> = loud.keys().flatten().cloned().collect();
        people.sort_by_cached_key(ToString::to_string);
        Speaking {
            us: loud.contains_key(&None),
            people,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn someone_speaks_a_little_past_their_last_loud_piece() {
        let talk = Talk::default();
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let (one, other): (Jid, Jid) = ("2@lid".parse().unwrap(), "1@lid".parse().unwrap());
        talk.heard(Some(&one), LOUD - 1, at(0));
        assert_eq!(talk.speaking(at(0)), Speaking::default(), "only a hiss");
        talk.heard(Some(&one), 40, at(0));
        talk.heard(Some(&other), 40, at(200));
        talk.heard(None, 40, at(200));
        assert_eq!(
            talk.speaking(at(300)),
            Speaking {
                us: true,
                people: vec![other.clone(), one.clone()],
            }
        );
        // Between two words.
        talk.heard(Some(&one), 0, at(400));
        talk.heard(Some(&one), 40, at(450));
        assert_eq!(talk.speaking(at(690)).people, [other, one.clone()]);
        // Silence puts them out with no further piece.
        assert_eq!(
            talk.speaking(at(800)),
            Speaking {
                us: false,
                people: vec![one],
            }
        );
        assert_eq!(talk.speaking(at(1000)), Speaking::default());
    }
}
