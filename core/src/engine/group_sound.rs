//! A group call's sound, person by person. Left to itself the library plays
//! a group's people mixed together and doesn't say whom one hears. Here their
//! sound comes as each sent it: it is decoded one by one, how loud each is
//! told ([`Talk`]), and mixed with the library's own mixer at its own pace,
//! so it plays as it would have. Ours goes the same way: encoded here, and
//! silenced here while the microphone is off ([`Mute`]), which the library
//! does only for the sound it encodes itself.
//!
//! One person's call isn't heard this way: the library changes its codec to
//! what the other side can hear, which sound encoded here couldn't follow. A
//! group's stays as it began.

use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::{Duration, Instant};

use tokio::runtime::Handle;
use tokio::time::MissedTickBehavior;
use whatsapp_rust::CallError;
use whatsapp_rust::bytes::Bytes;
use whatsapp_rust::voip::audio::{WaOpusDecoder, WaOpusEncoder};
use whatsapp_rust::voip::{
    AudioCodec, AudioFormat, AudioRtpProfile, EncodedAudioFrame, EncodedAudioSink,
    EncodedAudioSource,
};
use whatsapp_rust::wacore::voip::rtp::RTP_PAYLOAD_TYPE_MLOW_RED;
use whatsapp_rust::wacore::voip::{
    GROUP_MIX_CHUNK_SAMPLES, MlowDecoder, MlowEncoder, ParticipantAudioMixer,
};

use super::call_audio::{FRAME, frame_level};
use super::call_talk::Talk;

/// How much is played at a time, and how often, as the library does.
const SLICE: usize = GROUP_MIX_CHUNK_SAMPLES * 2;
const EVERY: Duration = Duration::from_millis(20);
/// Those whose sound is decoded at most: past a group call's size.
const MOST: usize = 64;
/// MLow's word for silence. A microphone that is off sends it, as the
/// library's does: with nothing at all, the others take the call for broken.
const SILENCE: &[u8] = &[0x90];

/// The others couldn't be told of our microphone: once more after so many
/// milliseconds each.
const TOLD_AGAIN: [u64; 3] = [300, 1000, 2000];

/// Whether our microphone is off.
#[derive(Default)]
pub(super) struct Mute {
    /// As it was last asked for: off at once.
    wanted: AtomicBool,
    /// As the call has it, which turns it on again only once the others were
    /// told: nobody is heard who shows as muted.
    told: Mutex<bool>,
    /// Held while they are told.
    telling: tokio::sync::Mutex<()>,
}

impl Mute {
    pub(super) fn new(muted: bool) -> Self {
        Self {
            wanted: AtomicBool::new(muted),
            told: Mutex::new(muted),
            telling: tokio::sync::Mutex::default(),
        }
    }

    pub(super) fn want(&self, muted: bool) {
        self.wanted.store(muted, Ordering::Relaxed);
    }

    /// The others were told, or couldn't be: `muted` reads what the call has.
    pub(super) fn told(&self, muted: impl FnOnce() -> bool) {
        let mut told = self.told.lock().unwrap_or_else(PoisonError::into_inner);
        *told = muted();
    }

    /// `tell`s the others how it is wanted, till they know, however often it
    /// is turned meanwhile: the last word is the one that counts. `has` reads
    /// what the call has. When they can't be told, that is what it stays at.
    pub(super) async fn settle<F: Future<Output = Result<(), CallError>>>(
        &self,
        tell: impl Fn(bool) -> F,
        has: impl Fn() -> bool,
    ) -> Option<bool> {
        let _telling = self.telling.lock().await;
        let mut waits = TOLD_AGAIN.iter();
        loop {
            let muted = self.wanted.load(Ordering::Relaxed);
            let told = tell(muted).await;
            self.told(&has);
            match told {
                Ok(()) if self.wanted.load(Ordering::Relaxed) == muted => return None,
                Ok(()) => waits = TOLD_AGAIN.iter(),
                Err(error) => {
                    let Some(wait) = waits.next() else {
                        log::warn!("call: our microphone not said to be on or off: {error}");
                        return Some(has());
                    };
                    tokio::time::sleep(Duration::from_millis(*wait)).await;
                }
            }
        }
    }

    fn is_on(&self) -> bool {
        self.wanted.load(Ordering::Relaxed)
            || *self.told.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

/// The two ends of a group call's sound to give the library, and the form it
/// is in: MLow in a video call and in any we answer, Opus in a voice call we
/// make or join by its link. An answer in Opus to a group's voice call was
/// left without the address of its sound, and never connected.
pub(super) fn ends(
    mic: async_channel::Receiver<Vec<i16>>,
    speaker: async_channel::Sender<Vec<i16>>,
    mlow: bool,
    mute: Arc<Mute>,
    talk: Arc<Talk>,
) -> (AudioFormat, Ours, Theirs) {
    let format = if mlow {
        AudioFormat::MLOW_16KHZ_60MS
    } else {
        AudioFormat::OPUS_16KHZ_60MS
    };
    let runtime = Handle::current();
    let ours = Ours {
        mic,
        codec: format.codec,
        mute,
        runtime: runtime.clone(),
    };
    let theirs = Theirs {
        speaker,
        talk,
        runtime,
    };
    (format, ours, theirs)
}

/// Our sound: encoded from when the call takes it.
pub(super) struct Ours {
    mic: async_channel::Receiver<Vec<i16>>,
    codec: AudioCodec,
    mute: Arc<Mute>,
    runtime: Handle,
}

impl EncodedAudioSource for Ours {
    fn frames(&self) -> async_channel::Receiver<Bytes> {
        // As few waiting as in the library's own way there.
        let (out, pieces) = async_channel::bounded(3);
        match Voice::new(self.codec) {
            Ok(voice) => {
                self.runtime
                    .spawn(speak(self.mic.clone(), out, voice, self.mute.clone()));
            }
            Err(error) => log::warn!("call: ours can't be encoded: {error}"),
        }
        pieces
    }
}

async fn speak(
    mic: async_channel::Receiver<Vec<i16>>,
    out: async_channel::Sender<Bytes>,
    mut voice: Voice,
    mute: Arc<Mute>,
) {
    while let Ok(mut frame) = mic.recv().await {
        if mute.is_on() {
            frame.fill(0);
        }
        if let Some(piece) = voice.encode(&frame)
            && out.send(piece).await.is_err()
        {
            break;
        }
    }
}

enum Voice {
    Mlow {
        encoder: Box<MlowEncoder>,
        piece: Vec<u8>,
    },
    Opus(WaOpusEncoder),
}

impl Voice {
    fn new(codec: AudioCodec) -> Result<Self, String> {
        Ok(match codec {
            AudioCodec::Mlow => Self::Mlow {
                encoder: Box::new(MlowEncoder::new()),
                piece: Vec::new(),
            },
            AudioCodec::Opus => {
                Self::Opus(WaOpusEncoder::new().map_err(|error| error.to_string())?)
            }
            other => return Err(format!("{other:?} isn't known")),
        })
    }

    /// One frame's piece; none for one that can't be encoded (the next can).
    fn encode(&mut self, frame: &[i16]) -> Option<Bytes> {
        match self {
            Self::Mlow { .. } if frame.iter().all(|sample| *sample == 0) => {
                Some(Bytes::from_static(SILENCE))
            }
            Self::Mlow { encoder, piece } => encoder
                .encode_i16_into(frame, piece)
                .is_ok()
                .then(|| Bytes::copy_from_slice(piece)),
            Self::Opus(encoder) => encoder.encode(frame).ok().map(Bytes::from),
        }
    }
}

/// Their sound: decoded and played while the call gives it.
pub(super) struct Theirs {
    speaker: async_channel::Sender<Vec<i16>>,
    talk: Arc<Talk>,
    runtime: Handle,
}

impl EncodedAudioSink for Theirs {
    fn frames(&self) -> async_channel::Sender<EncodedAudioFrame> {
        let (pieces, received) = async_channel::bounded(64);
        self.runtime
            .spawn(play(received, self.speaker.clone(), self.talk.clone()));
        pieces
    }
}

async fn play(
    pieces: async_channel::Receiver<EncodedAudioFrame>,
    speaker: async_channel::Sender<Vec<i16>>,
    talk: Arc<Talk>,
) {
    let mut room = Room::default();
    let mut ticks = tokio::time::interval(EVERY);
    // Held up, it goes on from there: what came meanwhile waits in the mixer.
    ticks.set_missed_tick_behavior(MissedTickBehavior::Skip);
    loop {
        tokio::select! {
            biased;
            _ = ticks.tick() => {
                let _ = speaker.try_send(room.slice());
            }
            piece = pieces.recv() => match piece {
                Ok(piece) => {
                    let now = Instant::now();
                    let level = room.hear(&piece, now);
                    if let Some(sender) = &piece.sender {
                        talk.heard(Some(&sender.to_non_ad()), level, now);
                    }
                }
                Err(_) => break,
            },
        }
    }
    log::info!(
        "a group's sound: {} pieces in MLow and {} in Opus decoded, {} couldn't be",
        room.mlow,
        room.opus,
        room.failed
    );
}

/// Those who are heard, each with decoders of their own: these go by what
/// came before, which another's would ruin.
#[derive(Default)]
struct Room {
    people: HashMap<String, Heard>,
    mixer: ParticipantAudioMixer,
    mlow: u32,
    opus: u32,
    failed: u32,
}

/// One device's sound.
struct Heard {
    /// The number the call has it by: another one is a sound that begins anew.
    pid: Option<u32>,
    /// It sends Opus as it is, not inside MLow.
    plain: bool,
    mlow: Option<Box<MlowDecoder>>,
    opus: Option<WaOpusDecoder>,
    last: Instant,
}

impl Heard {
    fn new(pid: Option<u32>, now: Instant) -> Self {
        Self {
            pid,
            plain: false,
            mlow: None,
            opus: None,
            last: now,
        }
    }
}

impl Room {
    /// Decodes a piece, to be mixed; how loud it is.
    fn hear(&mut self, piece: &EncodedAudioFrame, now: Instant) -> u8 {
        let who = piece
            .device
            .as_ref()
            .or(piece.sender.as_ref())
            .map(ToString::to_string)
            .or_else(|| piece.pid.map(|pid| pid.to_string()))
            .unwrap_or_default();
        if !self.people.contains_key(&who) && self.people.len() >= MOST {
            let longest_ago = self
                .people
                .iter()
                .min_by_key(|(_, heard)| heard.last)
                .map(|(who, _)| who.clone());
            if let Some(gone) = longest_ago {
                self.people.remove(&gone);
                self.mixer.reset(&gone);
            }
        }
        let heard = self
            .people
            .entry(who.clone())
            .or_insert_with(|| Heard::new(piece.pid, now));
        if heard.pid.is_some() && piece.pid.is_some() && heard.pid != piece.pid {
            *heard = Heard::new(piece.pid, now);
            self.mixer.reset(&who);
        }
        heard.pid = piece.pid.or(heard.pid);
        heard.last = now;
        let sound = if piece.codec == AudioCodec::Opus {
            let inside = piece.format.rtp_profile == AudioRtpProfile::Mlow;
            if !inside && !heard.plain {
                // Taken for MLow till now: what that made of it isn't played.
                heard.plain = true;
                if heard.mlow.take().is_some() {
                    self.mixer.reset(&who);
                }
            }
            if heard.opus.is_none() {
                heard.opus = WaOpusDecoder::new()
                    .inspect_err(|error| log::warn!("call: no Opus decoder: {error}"))
                    .ok();
            }
            let decoded = heard.opus.as_mut().and_then(|decoder| {
                if inside {
                    decoder.decode_mlow_escape(&piece.data)
                } else {
                    decoder.decode(&piece.data)
                }
                .map(<[i16]>::to_vec)
                .ok()
            });
            match decoded {
                Some(sound) => {
                    self.opus = self.opus.saturating_add(1);
                    sound
                }
                None => {
                    self.failed = self.failed.saturating_add(1);
                    vec![0; FRAME]
                }
            }
        } else {
            let decoder = heard
                .mlow
                .get_or_insert_with(|| Box::new(MlowDecoder::new()));
            decoder.set_redundancy(i32::from(piece.payload_type == RTP_PAYLOAD_TYPE_MLOW_RED));
            let sound = decoder
                .decode(&piece.data)
                .iter()
                .map(|sample| (sample * 32767.0).clamp(-32768.0, 32767.0) as i16)
                .collect();
            let report = decoder.take_frame_report();
            if report.concealed > 0 || report.off_point > 0 {
                self.failed = self.failed.saturating_add(1);
            } else {
                self.mlow = self.mlow.saturating_add(1);
            }
            sound
        };
        self.mixer.push(&who, &sound);
        frame_level(&sound)
    }

    /// What is played next of them all; silence where there is nothing.
    fn slice(&mut self) -> Vec<i16> {
        let mut slice = Vec::with_capacity(SLICE);
        while slice.len() < SLICE {
            match self.mixer.mix_chunk() {
                Some(chunk) => slice.extend(chunk),
                None => slice.resize(slice.len() + GROUP_MIX_CHUNK_SAMPLES, 0),
            }
        }
        slice
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A frame of a tone, going on from the `at`th.
    fn tone(hertz: f32, at: usize) -> Vec<i16> {
        (0..FRAME)
            .map(|sample| {
                let time = (at * FRAME + sample) as f32 / 16_000.0;
                (8_000.0 * (2.0 * std::f32::consts::PI * hertz * time).sin()) as i16
            })
            .collect()
    }

    fn piece(who: &str, pid: u32, format: AudioFormat, data: Bytes) -> EncodedAudioFrame {
        let device: whatsapp_rust::Jid = who.parse().unwrap();
        EncodedAudioFrame::builder()
            .format(format)
            .codec(format.codec)
            .data(data)
            .payload_type(format.rtp_payload_type)
            .sequence_number(0)
            .timestamp(0)
            .marker(false)
            .sender(device.to_non_ad())
            .device(device)
            .pid(pid)
            .build()
    }

    /// How much of a tone is in a sound.
    fn holds(sound: &[i16], hertz: f32) -> f32 {
        let (mut re, mut im) = (0.0, 0.0);
        for (at, sample) in sound.iter().enumerate() {
            let angle = 2.0 * std::f32::consts::PI * hertz * at as f32 / 16_000.0;
            re += f32::from(*sample) * angle.cos();
            im += f32::from(*sample) * angle.sin();
        }
        (re * re + im * im).sqrt() * 2.0 / sound.len() as f32
    }

    #[test]
    fn each_is_decoded_alone_and_all_are_heard_together() {
        for format in [AudioFormat::MLOW_16KHZ_60MS, AudioFormat::OPUS_16KHZ_60MS] {
            let mut room = Room::default();
            let mut voices = [440.0, 1_000.0].map(|hertz| (hertz, Voice::new(format.codec)));
            let now = Instant::now();
            let mut played = Vec::new();
            // No longer: Opus takes a tone that goes on for a noise, and
            // sends no more of it.
            for at in 0..9 {
                for ((hertz, voice), who) in voices.iter_mut().zip(["1:2@lid", "2:3@lid"]) {
                    let data = voice.as_mut().unwrap().encode(&tone(*hertz, at)).unwrap();
                    assert!(format.accepts_encoded_payload(&data));
                    let level = room.hear(&piece(who, 1, format, data), now);
                    assert!(level > 30, "{who} is loud: {level}");
                }
                // A frame's time is three slices.
                for _ in 0..3 {
                    let slice = room.slice();
                    assert_eq!(slice.len(), SLICE);
                    played.extend(slice);
                }
            }
            let late = &played[played.len() / 2..];
            for hertz in [440.0, 1_000.0] {
                assert!(holds(late, hertz) > 4_000.0, "{hertz} in {format:?}");
            }
            assert_eq!(room.failed, 0);
            assert_eq!(room.mlow + room.opus, 18);
        }
    }

    #[test]
    fn a_sound_that_begins_anew_doesnt_go_on_from_the_old_one() {
        let format = AudioFormat::MLOW_16KHZ_60MS;
        let mut room = Room::default();
        let mut voice = Voice::new(format.codec).unwrap();
        let now = Instant::now();
        for at in 0..3 {
            let data = voice.encode(&tone(440.0, at)).unwrap();
            room.hear(&piece("1:2@lid", 1, format, data), now);
        }
        assert!(room.slice().iter().any(|sample| *sample != 0));
        // Gone and back: under another number.
        let silence = Bytes::from_static(SILENCE);
        assert_eq!(room.hear(&piece("1:2@lid", 9, format, silence), now), 0);
        assert!(room.slice().iter().all(|sample| *sample == 0));
        assert_eq!(room.people.len(), 1);
    }

    #[test]
    fn what_cant_be_decoded_is_silence() {
        let mut room = Room::default();
        let now = Instant::now();
        let format = AudioFormat::OPUS_16KHZ_60MS;
        let broken = Bytes::from_static(&[0xFF, 0xFF, 1, 2]);
        assert_eq!(room.hear(&piece("1:2@lid", 1, format, broken), now), 0);
        assert_eq!(room.failed, 1);
    }

    #[test]
    fn only_so_many_are_decoded() {
        let mut room = Room::default();
        let now = Instant::now();
        let format = AudioFormat::MLOW_16KHZ_60MS;
        for n in 0..=MOST {
            let silence = Bytes::from_static(SILENCE);
            let at = now + Duration::from_millis(n as u64);
            room.hear(&piece(&format!("{n}:1@lid"), 1, format, silence), at);
        }
        assert_eq!(room.people.len(), MOST);
        assert!(!room.people.contains_key("0:1@lid"));
    }

    #[test]
    fn a_microphone_is_on_again_only_once_the_others_were_told() {
        let mute = Mute::default();
        assert!(!mute.is_on());
        mute.want(true);
        assert!(mute.is_on(), "at once");
        mute.told(|| true);
        mute.want(false);
        assert!(mute.is_on(), "they still see it off");
        mute.told(|| false);
        assert!(!mute.is_on());
        // Turned off again while they were being told it is on.
        mute.want(true);
        mute.told(|| false);
        assert!(mute.is_on());
        assert!(Mute::new(true).is_on());
    }

    #[tokio::test]
    async fn the_last_word_on_the_microphone_counts() {
        let mute = Arc::new(Mute::new(true));
        let (call, tries) = (AtomicBool::new(true), std::cell::Cell::new(0));
        let has = || call.load(Ordering::Relaxed);
        // On; off again while they are being told; then on after all.
        mute.want(false);
        let stands = mute
            .settle(
                |muted| {
                    let at = tries.get();
                    tries.set(at + 1);
                    let (mute, call) = (&mute, &call);
                    async move {
                        if at < 2 {
                            mute.want(at == 0);
                        }
                        call.store(muted, Ordering::Relaxed);
                        Ok(())
                    }
                },
                has,
            )
            .await;
        assert_eq!(
            (stands, tries.get(), has(), mute.is_on()),
            (None, 3, false, false)
        );
        // They can't be told it is on: it stays off, and that is said.
        mute.want(true);
        mute.settle(
            |_| async {
                call.store(true, Ordering::Relaxed);
                Ok(())
            },
            has,
        )
        .await;
        mute.want(false);
        let fails = |_| {
            tries.set(tries.get() + 1);
            async { Err(CallError::Response("no way".into())) }
        };
        let stands = mute.settle(fails, has).await;
        assert_eq!((stands, tries.get(), mute.is_on()), (Some(true), 7, true));
    }

    #[tokio::test]
    async fn a_microphone_that_is_off_sends_silence() {
        for (mlow, format) in [
            (true, AudioFormat::MLOW_16KHZ_60MS),
            (false, AudioFormat::OPUS_16KHZ_60MS),
        ] {
            let (mic, taken) = async_channel::bounded(3);
            let (speaker, _) = async_channel::bounded(3);
            let mute = Arc::new(Mute::new(true));
            let (chosen, ours, _) = ends(taken, speaker, mlow, mute.clone(), Arc::default());
            assert_eq!(chosen, format);
            let pieces = ours.frames();
            let mut room = Room::default();
            let now = Instant::now();
            let mut loudest = |data| room.hear(&piece("1:2@lid", 1, format, data), now);
            for at in 0..8 {
                mic.send(tone(440.0, at)).await.unwrap();
                let data = pieces.recv().await.unwrap();
                assert!(format.accepts_encoded_payload(&data));
                assert_eq!(loudest(data), 0, "{format:?}");
            }
            mute.want(false);
            mute.told(|| false);
            let mut level = 0;
            for at in 0..8 {
                mic.send(tone(440.0, at)).await.unwrap();
                level = level.max(loudest(pieces.recv().await.unwrap()));
            }
            assert!(level > 30, "{format:?}: {level}");
        }
    }

    #[tokio::test]
    async fn they_are_played_at_an_even_pace_and_named() {
        let (_, taken) = async_channel::bounded(3);
        let (speaker, played) = async_channel::unbounded();
        let talk = Arc::new(Talk::default());
        let mute = Arc::default();
        let (format, _, theirs) = ends(taken, speaker, true, mute, talk.clone());
        let pieces = theirs.frames();
        drop(theirs);
        let mut voice = Voice::new(format.codec).unwrap();
        let begun = Instant::now();
        for at in 0..6 {
            let data = voice.encode(&tone(440.0, at)).unwrap();
            pieces.try_send(piece("1:2@lid", 1, format, data)).unwrap();
            tokio::time::sleep(Duration::from_millis(60)).await;
        }
        let who = talk.speaking(Instant::now());
        let one: whatsapp_rust::Jid = "1@lid".parse().unwrap();
        assert_eq!(who.people, [one]);
        assert!(!who.us);
        drop(pieces);
        let mut slices = 0;
        let mut loud = false;
        while let Ok(slice) = played.recv().await {
            slices += 1;
            loud |= frame_level(&slice) > 30;
        }
        let expected = begun.elapsed().as_millis() as usize / 20;
        assert!(loud);
        assert!(slices <= expected + 2, "{slices} of {expected}");
        assert!(slices * 2 > expected, "{slices} of {expected}");
    }
}
