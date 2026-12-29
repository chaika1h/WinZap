//! A call's sound: the microphone and the speaker, through Windows' audio
//! (WASAPI, by cpal), in the form the library takes and gives it: frames of
//! 60 ms of 16 kHz mono. After the library's own call example.
//!
//! Each device has a thread of its own, holding its stream (which can't
//! move between threads) while the call lasts. The device's callback only
//! mixes down to mono and pushes into a lock-free ring; the thread moves
//! the sound between the ring and the call, resampled. When the call lets
//! go of its end, the thread ends and the device is freed.
//!
//! The devices can be changed while the call lasts ([`Devices::switch`]):
//! a new thread starts on the same channel, then the old one stops.

use std::sync::Arc;
use std::sync::atomic::{AtomicBool, AtomicI32, AtomicU8, Ordering};
use std::time::Duration;

use cpal::traits::{DeviceTrait, HostTrait, StreamTrait};
use cpal::{I24, Sample, SampleFormat, U24};
use ringbuf::HeapRb;
use ringbuf::traits::{Consumer as _, Observer as _, Producer as _, Split as _};
use serde::Deserialize;

/// The call's sound: 16 kHz, in frames of 960 samples (60 ms).
const RATE: u32 = 16_000;
pub(super) const FRAME: usize = 960;

/// A device picked in Settings ("Video and audio"): Windows' id for it and
/// its name. Both empty: the system's default.
#[derive(Debug, Default, Clone, PartialEq, Eq, Deserialize)]
pub(crate) struct Wanted {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub name: String,
}

/// A call's two ends, to hand the library, what the microphone heard, live
/// loudness levels (0..=100), and the devices behind them.
pub(super) struct Opened {
    pub mic: async_channel::Receiver<Vec<i16>>,
    pub speaker: async_channel::Sender<Vec<i16>>,
    /// The loudest sample the microphone gave so far: still 0 a few
    /// seconds in, Windows is giving silence (its privacy setting, or a
    /// muted device).
    pub heard: Arc<AtomicI32>,
    /// Peak loudness (0..=100) since the last poll, for the live wave.
    pub mic_level: Arc<AtomicU8>,
    pub speaker_level: Arc<AtomicU8>,
    pub gone: Arc<Gone>,
    pub devices: Devices,
}

/// Which of the two devices is gone, if one is: a headset pulled out, or its
/// battery empty. One picked by name takes its stream with it; Windows moves
/// only its default one's by itself.
#[derive(Default)]
pub(super) struct Gone {
    mic: AtomicBool,
    speaker: AtomicBool,
}

impl Gone {
    /// Said once each.
    pub(super) fn take(&self) -> (bool, bool) {
        (
            self.mic.swap(false, Ordering::Relaxed),
            self.speaker.swap(false, Ordering::Relaxed),
        )
    }
}

/// What a device's stream says went wrong: it is `gone` when that is for good
/// and the call hasn't left it (`stop`) already.
fn stream_failed(what: &str, error: &cpal::Error, stop: &AtomicBool, gone: &AtomicBool) {
    log::warn!("{what}: {error}");
    if ends_stream(error.kind()) && !stop.load(Ordering::Relaxed) {
        gone.store(true, Ordering::Relaxed);
    }
}

fn ends_stream(kind: cpal::ErrorKind) -> bool {
    matches!(
        kind,
        cpal::ErrorKind::DeviceNotAvailable | cpal::ErrorKind::StreamInvalidated
    )
}

/// The devices a call's sound goes through, kept while it lasts so they
/// can be changed. Dropped, both threads stop.
pub(super) struct Devices {
    mic: Wanted,
    speaker: Wanted,
    /// The ends the threads use (the library has the others).
    mic_frames: async_channel::Sender<Vec<i16>>,
    speaker_frames: async_channel::Receiver<Vec<i16>>,
    mic_stop: Arc<AtomicBool>,
    speaker_stop: Arc<AtomicBool>,
    heard: Arc<AtomicI32>,
    mic_level: Arc<AtomicU8>,
    speaker_level: Arc<AtomicU8>,
    gone: Arc<Gone>,
}

impl Devices {
    /// Moves the call to Windows' own choice, for those that are gone. Each
    /// side is tried on its own so a missing fallback on one does not stop the
    /// other from moving. Returns the notices of it; the window shows one at a
    /// time, so the one that has no other is said last.
    pub(super) fn leave_gone(&mut self, mic: bool, speaker: bool) -> Vec<&'static str> {
        self.forget(mic, speaker);
        let host = cpal::default_host();
        let default = Wanted::default();
        let mut moved = Vec::new();
        let mut lost = Vec::new();
        if speaker {
            match self.open_speaker(&host, &default) {
                Ok(()) => moved.push("speaker_gone"),
                Err(error) => {
                    log::warn!("call: no other speaker: {error}");
                    lost.push("speaker_lost");
                }
            }
        }
        if mic {
            match self.open_mic(&host, &default) {
                Ok(()) => moved.push("mic_gone"),
                Err(error) => {
                    log::warn!("call: no other microphone: {error}");
                    lost.push("mic_lost");
                }
            }
        }
        moved.extend(lost);
        moved
    }

    /// Those that are gone are nobody's choice any more, so that whichever is
    /// picked next is opened: the same one plugged in again, or Windows' own.
    fn forget(&mut self, mic: bool, speaker: bool) {
        let none = Wanted {
            id: String::new(),
            name: "\0".to_owned(),
        };
        if mic {
            self.mic = none.clone();
        }
        if speaker {
            self.speaker = none;
        }
    }

    /// Moves the call to other devices (those not changed stay). Blocks a
    /// moment: off the engine's thread. On failure the old ones go on; one
    /// that can't be opened doesn't keep the other from it.
    pub(super) fn switch(&mut self, mic: &Wanted, speaker: &Wanted) -> Result<(), String> {
        let host = cpal::default_host();
        let heard = if *mic == self.mic {
            Ok(())
        } else {
            self.open_mic(&host, mic)
        };
        let played = if *speaker == self.speaker {
            Ok(())
        } else {
            self.open_speaker(&host, speaker)
        };
        heard.and(played)
    }

    fn open_mic(&mut self, host: &cpal::Host, mic: &Wanted) -> Result<(), String> {
        let input = pick(host, true, mic).ok_or("no microphone")?;
        let stop = Arc::new(AtomicBool::new(false));
        start_mic(
            input,
            self.mic_frames.clone(),
            self.heard.clone(),
            self.mic_level.clone(),
            stop.clone(),
            self.gone.clone(),
        )?;
        std::mem::replace(&mut self.mic_stop, stop).store(true, Ordering::Release);
        self.mic = mic.clone();
        Ok(())
    }

    fn open_speaker(&mut self, host: &cpal::Host, speaker: &Wanted) -> Result<(), String> {
        let output = pick(host, false, speaker).ok_or("no speaker")?;
        let stop = Arc::new(AtomicBool::new(false));
        start_speaker(
            output,
            self.speaker_frames.clone(),
            self.speaker_level.clone(),
            stop.clone(),
            self.gone.clone(),
        )?;
        std::mem::replace(&mut self.speaker_stop, stop).store(true, Ordering::Release);
        self.speaker = speaker.clone();
        Ok(())
    }
}

impl Drop for Devices {
    fn drop(&mut self) {
        self.mic_stop.store(true, Ordering::Relaxed);
        self.speaker_stop.store(true, Ordering::Relaxed);
    }
}

/// Opens the microphone and the speaker. Blocks a moment (the devices
/// start): call it off the engine's thread.
pub(super) fn open(mic: &Wanted, speaker: &Wanted) -> Result<Opened, String> {
    let host = cpal::default_host();
    let input = pick(&host, true, mic).ok_or("no microphone")?;
    let output = pick(&host, false, speaker).ok_or("no speaker")?;
    let heard = Arc::new(AtomicI32::new(0));
    let mic_level = Arc::new(AtomicU8::new(0));
    let speaker_level = Arc::new(AtomicU8::new(0));
    let gone = Arc::<Gone>::default();
    // A few frames at most waiting: a call that falls behind loses sound
    // rather than lagging.
    let (mic_frames, mic_end) = async_channel::bounded::<Vec<i16>>(3);
    let (speaker_end, speaker_frames) = async_channel::bounded::<Vec<i16>>(64);
    let mic_stop = Arc::new(AtomicBool::new(false));
    let speaker_stop = Arc::new(AtomicBool::new(false));
    start_mic(
        input,
        mic_frames.clone(),
        heard.clone(),
        mic_level.clone(),
        mic_stop.clone(),
        gone.clone(),
    )?;
    let devices = Devices {
        mic: mic.clone(),
        speaker: speaker.clone(),
        mic_frames,
        speaker_frames: speaker_frames.clone(),
        mic_stop,
        speaker_stop: speaker_stop.clone(),
        heard: heard.clone(),
        mic_level: mic_level.clone(),
        speaker_level: speaker_level.clone(),
        gone: gone.clone(),
    };
    // (A speaker that fails stops the microphone too: `devices` drops.)
    start_speaker(
        output,
        speaker_frames,
        speaker_level.clone(),
        speaker_stop,
        gone.clone(),
    )?;
    Ok(Opened {
        mic: mic_end,
        speaker: speaker_end,
        heard,
        mic_level,
        speaker_level,
        gone,
        devices,
    })
}

/// The device asked for: by Windows' id (the app's has the endpoint's id
/// inside it), else by name, else the default.
fn pick(host: &cpal::Host, input: bool, wanted: &Wanted) -> Option<cpal::Device> {
    if !wanted.id.is_empty() || !wanted.name.is_empty() {
        let devices = if input {
            host.input_devices().map(|all| all.collect::<Vec<_>>())
        } else {
            host.output_devices().map(|all| all.collect::<Vec<_>>())
        }
        .unwrap_or_default();
        let id = wanted.id.to_ascii_lowercase();
        let by_id = devices.iter().position(|device| {
            device.id().is_ok_and(|found| {
                let found = found.id().to_ascii_lowercase();
                !found.is_empty() && !id.is_empty() && id.contains(&found)
            })
        });
        let by_name = || {
            devices.iter().position(|device| {
                device
                    .description()
                    .is_ok_and(|found| !wanted.name.is_empty() && found.name() == wanted.name)
            })
        };
        if let Some(found) = by_id.or_else(by_name) {
            return devices.into_iter().nth(found);
        }
    }
    if input {
        host.default_input_device()
    } else {
        host.default_output_device()
    }
}

fn config_of(
    device: &cpal::Device,
    input: bool,
) -> Result<(cpal::StreamConfig, SampleFormat), String> {
    let supported = if input {
        device.default_input_config()
    } else {
        device.default_output_config()
    }
    .map_err(|error| error.to_string())?;
    let format = supported.sample_format();
    Ok((supported.into(), format))
}

/// A low-pass filter (windowed sinc): the microphone's sound is cut above
/// what 16 kHz can carry before it is resampled to it, else what is above
/// folds back into it as a harsh, crackling hiss.
struct LowPass {
    taps: Vec<f32>,
    history: Vec<f32>,
    at: usize,
}

impl LowPass {
    /// `cutoff` Hz at `rate`, with `count` taps (odd).
    fn new(rate: u32, cutoff: f32, count: usize) -> Self {
        let middle = (count / 2) as f32;
        let fraction = cutoff / rate as f32;
        let mut taps: Vec<f32> = (0..count)
            .map(|index| {
                let x = index as f32 - middle;
                let sinc = if x == 0.0 {
                    2.0 * fraction
                } else {
                    (2.0 * std::f32::consts::PI * fraction * x).sin() / (std::f32::consts::PI * x)
                };
                // Blackman window.
                let phase = 2.0 * std::f32::consts::PI * index as f32 / (count - 1) as f32;
                sinc * (0.42 - 0.5 * phase.cos() + 0.08 * (2.0 * phase).cos())
            })
            .collect();
        let sum: f32 = taps.iter().sum();
        for tap in &mut taps {
            *tap /= sum;
        }
        Self {
            history: vec![0.0; count],
            taps,
            at: 0,
        }
    }

    fn filter(&mut self, input: &[i16], out: &mut Vec<i16>) {
        let count = self.taps.len();
        for sample in input {
            self.history[self.at] = f32::from(*sample);
            self.at = (self.at + 1) % count;
            // The oldest sample first, as the taps run.
            let mut sum = 0.0;
            for (index, tap) in self.taps.iter().enumerate() {
                sum += tap * self.history[(self.at + index) % count];
            }
            out.push(sum.round().clamp(-32768.0, 32767.0) as i16);
        }
    }
}

/// Resamples `source` (at `from` Hz) onto `out` (at `to`), linearly,
/// carrying the fraction between blocks so their joins don't click.
fn resample(source: &[i16], from: u32, to: u32, position: &mut f64, out: &mut Vec<i16>) {
    if source.is_empty() {
        return;
    }
    let step = f64::from(from) / f64::from(to);
    let mut at = *position;
    while at < source.len() as f64 {
        let index = at as usize;
        let fraction = at - index as f64;
        let here = f64::from(source[index]);
        let next = source.get(index + 1).map_or(here, |next| f64::from(*next));
        out.push((here + (next - here) * fraction).round() as i16);
        at += step;
    }
    *position = at - source.len() as f64;
}

/// Perceived loudness of a 16-bit PCM frame, on 0..=100 (calibrated for speech).
pub(super) fn frame_level(samples: &[i16]) -> u8 {
    if samples.is_empty() {
        return 0;
    }
    let sum_sq: f64 = samples
        .iter()
        .map(|&s| {
            let v = f64::from(s);
            v * v
        })
        .sum();
    let rms = (sum_sq / samples.len() as f64).sqrt();
    // Ignore low background floor (< 180) so silence reads 0; full speech ~8000.
    if rms < 180.0 {
        return 0;
    }
    (((rms - 180.0) / 7_500.0).min(1.0) * 100.0).round() as u8
}

/// The microphone, as frames on `frames`; it stops once the call drops
/// the channel's other end, or `stop` is set.
fn start_mic(
    device: cpal::Device,
    frames: async_channel::Sender<Vec<i16>>,
    heard: Arc<AtomicI32>,
    level: Arc<AtomicU8>,
    stop: Arc<AtomicBool>,
    gone: Arc<Gone>,
) -> Result<(), String> {
    let given_up = stop.clone();
    let (config, format) = config_of(&device, true)?;
    let rate = config.sample_rate;
    let channels = usize::from(config.channels).max(1);
    let (started, start) = std::sync::mpsc::channel::<Result<(), String>>();
    std::thread::Builder::new()
        .name("call microphone".into())
        .spawn(move || {
            // About a second of the device's sound.
            let ring = HeapRb::<i16>::new(rate as usize);
            let (producer, mut consumer) = ring.split();
            let left = stop.clone();
            let failed = move |error: cpal::Error| {
                stream_failed("microphone", &error, &left, &gone.mic);
            };
            let stream = match input_stream(&device, &config, format, channels, producer, failed)
                .and_then(|stream| {
                    stream
                        .play()
                        .map(|()| stream)
                        .map_err(|error| error.to_string())
                }) {
                Ok(stream) => stream,
                Err(error) => {
                    let _ = started.send(Err(error));
                    return;
                }
            };
            let _ = started.send(Ok(()));
            let mut popped = vec![0i16; (rate as usize / 4).max(FRAME)];
            let mut gathered: Vec<i16> = Vec::with_capacity(FRAME * 2);
            let mut filtered: Vec<i16> = Vec::with_capacity(popped.len());
            let mut position = 0.0;
            // Cut above 7 kHz (16 kHz carries up to 8) before going down to it.
            let mut lowpass = (rate > RATE).then(|| LowPass::new(rate, 7_000.0, 127));
            while !frames.is_closed() && !stop.load(Ordering::Relaxed) {
                let count = consumer.pop_slice(&mut popped);
                if count == 0 {
                    std::thread::sleep(Duration::from_millis(5));
                    continue;
                }
                let sound = match &mut lowpass {
                    Some(lowpass) => {
                        filtered.clear();
                        lowpass.filter(&popped[..count], &mut filtered);
                        &filtered[..]
                    }
                    None => &popped[..count],
                };
                resample(sound, rate, RATE, &mut position, &mut gathered);
                while gathered.len() >= FRAME {
                    let rest = gathered.split_off(FRAME);
                    let frame = std::mem::replace(&mut gathered, rest);
                    let loudest = frame
                        .iter()
                        .map(|sample| i32::from(*sample).abs())
                        .max()
                        .unwrap_or(0);
                    heard.fetch_max(loudest, Ordering::Relaxed);
                    level.fetch_max(frame_level(&frame), Ordering::Relaxed);
                    let _ = frames.try_send(frame);
                }
            }
            drop(stream);
        })
        .map_err(|error| error.to_string())?;
    match start.recv_timeout(Duration::from_secs(5)) {
        Ok(Ok(())) => Ok(()),
        Ok(Err(error)) => Err(format!("microphone: {error}")),
        Err(_) => {
            // Should it open after all, it is not to be heard beside the other.
            given_up.store(true, Ordering::Relaxed);
            Err("microphone did not start".into())
        }
    }
}

fn input_stream<P>(
    device: &cpal::Device,
    config: &cpal::StreamConfig,
    format: SampleFormat,
    channels: usize,
    mut producer: P,
    failed: impl FnMut(cpal::Error) + Send + 'static,
) -> Result<cpal::Stream, String>
where
    P: ringbuf::traits::Producer<Item = i16> + Send + 'static,
{
    macro_rules! build {
        ($sample:ty) => {{
            let mut mono: Vec<i16> = Vec::with_capacity(4096);
            device
                .build_input_stream(
                    config.clone(),
                    move |data: &[$sample], _| {
                        mono.clear();
                        for frame in data.chunks(channels) {
                            let sum: i32 = frame
                                .iter()
                                .map(|sample| i32::from(i16::from_sample(*sample)))
                                .sum();
                            mono.push((sum / channels as i32) as i16);
                        }
                        let _ = producer.push_slice(&mono);
                    },
                    failed,
                    None,
                )
                .map_err(|error| error.to_string())
        }};
    }
    match format {
        SampleFormat::I8 => build!(i8),
        SampleFormat::I16 => build!(i16),
        SampleFormat::I32 => build!(i32),
        SampleFormat::U8 => build!(u8),
        SampleFormat::U16 => build!(u16),
        SampleFormat::U32 => build!(u32),
        SampleFormat::I24 => build!(I24),
        SampleFormat::U24 => build!(U24),
        SampleFormat::F32 => build!(f32),
        SampleFormat::F64 => build!(f64),
        other => Err(format!("unsupported sample format {other:?}")),
    }
}

/// The speaker: frames from `frames` are played; it stops once every
/// sender is gone, or `stop` is set.
fn start_speaker(
    device: cpal::Device,
    frames: async_channel::Receiver<Vec<i16>>,
    level: Arc<AtomicU8>,
    stop: Arc<AtomicBool>,
    gone: Arc<Gone>,
) -> Result<(), String> {
    let given_up = stop.clone();
    let (config, format) = config_of(&device, false)?;
    let rate = config.sample_rate;
    let channels = usize::from(config.channels).max(1);
    let (started, start) = std::sync::mpsc::channel::<Result<(), String>>();
    std::thread::Builder::new()
        .name("call speaker".into())
        .spawn(move || {
            let ring = HeapRb::<i16>::new(rate as usize);
            let (mut producer, consumer) = ring.split();
            // (Windows asks for sound every 10 ms and the call gives it in
            // 60 ms: the speaker waits for a cushion of it, see `output_stream`.)
            let left = stop.clone();
            let failed = move |error: cpal::Error| {
                stream_failed("speaker", &error, &left, &gone.speaker);
            };
            let stream = match output_stream(&device, &config, format, channels, consumer, failed)
                .and_then(|stream| {
                    stream
                        .play()
                        .map(|()| stream)
                        .map_err(|error| error.to_string())
                }) {
                Ok(stream) => stream,
                Err(error) => {
                    let _ = started.send(Err(error));
                    return;
                }
            };
            let _ = started.send(Ok(()));
            let mut resampled: Vec<i16> = Vec::with_capacity(4096);
            let mut position = 0.0;
            // The call's clock and the speaker's drift apart: sound waiting
            // past this is let go of (a little at a time), so the call never
            // falls behind, nor the ring overflows.
            let most_waiting = rate as usize / 4;
            let settle_at = rate as usize / 8;
            while !stop.load(Ordering::Acquire) {
                let frame = match frames.try_recv() {
                    Ok(frame) => frame,
                    Err(async_channel::TryRecvError::Empty) => {
                        std::thread::sleep(Duration::from_millis(5));
                        continue;
                    }
                    Err(async_channel::TryRecvError::Closed) => break,
                };
                if stop.load(Ordering::Acquire) {
                    break;
                }
                level.fetch_max(frame_level(&frame), Ordering::Relaxed);
                resampled.clear();
                resample(&frame, RATE, rate, &mut position, &mut resampled);
                let waiting = producer.occupied_len();
                let skip = if waiting > most_waiting {
                    (waiting - settle_at).min(resampled.len() / 2)
                } else {
                    0
                };
                let _ = producer.push_slice(&resampled[skip..]);
            }
            drop(stream);
        })
        .map_err(|error| error.to_string())?;
    match start.recv_timeout(Duration::from_secs(5)) {
        Ok(Ok(())) => Ok(()),
        Ok(Err(error)) => Err(format!("speaker: {error}")),
        Err(_) => {
            given_up.store(true, Ordering::Relaxed);
            Err("speaker did not start".into())
        }
    }
}

fn output_stream<C>(
    device: &cpal::Device,
    config: &cpal::StreamConfig,
    format: SampleFormat,
    channels: usize,
    mut consumer: C,
    failed: impl FnMut(cpal::Error) + Send + 'static,
) -> Result<cpal::Stream, String>
where
    C: ringbuf::traits::Consumer<Item = i16> + Send + 'static,
{
    // A cushion (80 ms) before playing, at the start and again whenever the
    // sound ran out: played as it comes, a late frame stops and starts it
    // over and over, which crackles. Running out, it fades instead of
    // dropping to silence at once (a click).
    let cushion = config.sample_rate as usize * 8 / 100;
    macro_rules! build {
        ($sample:ty) => {{
            let mut waiting = true;
            let mut last = 0.0f32;
            device
                .build_output_stream(
                    config.clone(),
                    move |data: &mut [$sample], _| {
                        for frame in data.chunks_mut(channels) {
                            if waiting && consumer.occupied_len() >= cushion {
                                waiting = false;
                            }
                            let sample = if waiting { None } else { consumer.try_pop() };
                            match sample {
                                Some(sample) => last = f32::from(sample),
                                None => {
                                    waiting = true;
                                    last *= 0.995;
                                }
                            }
                            let value = <$sample>::from_sample(last.round() as i16);
                            for out in frame.iter_mut() {
                                *out = value;
                            }
                        }
                    },
                    failed,
                    None,
                )
                .map_err(|error| error.to_string())
        }};
    }
    match format {
        SampleFormat::I8 => build!(i8),
        SampleFormat::I16 => build!(i16),
        SampleFormat::I32 => build!(i32),
        SampleFormat::U8 => build!(u8),
        SampleFormat::U16 => build!(u16),
        SampleFormat::U32 => build!(u32),
        SampleFormat::I24 => build!(I24),
        SampleFormat::U24 => build!(U24),
        SampleFormat::F32 => build!(f32),
        SampleFormat::F64 => build!(f64),
        other => Err(format!("unsupported sample format {other:?}")),
    }
}

/// Windows' timer to 1 ms while a call lasts (its default is ~15 ms), so
/// the microphone's thread wakes on time, as audio apps do.
pub(super) struct FineTimer;

impl FineTimer {
    pub(super) fn start() -> Self {
        #[cfg(windows)]
        unsafe {
            timeBeginPeriod(1);
        }
        Self
    }
}

impl Drop for FineTimer {
    fn drop(&mut self) {
        #[cfg(windows)]
        unsafe {
            timeEndPeriod(1);
        }
    }
}

#[cfg(windows)]
#[link(name = "winmm")]
unsafe extern "system" {
    fn timeBeginPeriod(period: u32) -> u32;
    fn timeEndPeriod(period: u32) -> u32;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_device_that_went_is_opened_when_it_is_picked_again() {
        let headset = Wanted {
            id: "{0.0.1.00000000}.{headset}".into(),
            name: "Headset".into(),
        };
        let (mic_frames, _mic) = async_channel::bounded(1);
        let (_speaker, speaker_frames) = async_channel::bounded(1);
        let mut devices = Devices {
            mic: headset.clone(),
            speaker: headset.clone(),
            mic_frames,
            speaker_frames,
            mic_stop: Arc::default(),
            speaker_stop: Arc::default(),
            heard: Arc::default(),
            mic_level: Arc::default(),
            speaker_level: Arc::default(),
            gone: Arc::default(),
        };
        // With no other microphone it stays so until one is picked, and what
        // is picked is opened only when it isn't the one there is.
        devices.forget(true, false);
        assert_ne!(devices.mic, headset);
        assert_ne!(devices.mic, Wanted::default());
        assert_eq!(devices.speaker, headset);
        devices.forget(false, true);
        assert_ne!(devices.speaker, headset);
    }

    #[test]
    fn resampling_keeps_the_length_in_proportion() {
        let source = vec![100i16; 4800];
        let mut out = Vec::new();
        let mut position = 0.0;
        // 48 kHz to 16 kHz, in two blocks: a third as many, no click between.
        resample(&source[..2400], 48_000, RATE, &mut position, &mut out);
        resample(&source[2400..], 48_000, RATE, &mut position, &mut out);
        assert_eq!(out.len(), 1600);
        assert!(out.iter().all(|sample| *sample == 100));
        // And back up.
        let mut up = Vec::new();
        let mut position = 0.0;
        resample(&out, RATE, 48_000, &mut position, &mut up);
        // (Within a sample: the fraction carries into the next block.)
        assert!(up.len().abs_diff(4800) <= 1);
    }

    #[test]
    fn the_low_pass_keeps_speech_and_cuts_what_16_khz_cannot_carry() {
        let rate = 48_000;
        let level = |hz: f32| {
            let mut lowpass = LowPass::new(rate, 7_000.0, 127);
            let input: Vec<i16> = (0..4_800)
                .map(|n| {
                    (10_000.0 * (2.0 * std::f32::consts::PI * hz * n as f32 / rate as f32).sin())
                        as i16
                })
                .collect();
            let mut out = Vec::new();
            lowpass.filter(&input, &mut out);
            // Past the filter's start.
            out[500..]
                .iter()
                .map(|sample| i32::from(*sample).abs())
                .max()
                .unwrap_or(0)
        };
        // A voice's 1 kHz goes through; 12 kHz (which would fold to 4 kHz) doesn't.
        assert!(level(1_000.0) > 9_000, "{}", level(1_000.0));
        assert!(level(12_000.0) < 200, "{}", level(12_000.0));
    }

    #[test]
    fn a_device_is_gone_when_its_stream_is_not_for_a_moments_trouble() {
        use cpal::{Error, ErrorKind};
        let (stop, gone) = (AtomicBool::new(false), Gone::default());
        stream_failed("test", &Error::new(ErrorKind::Xrun), &stop, &gone.mic);
        // Windows moved its default one's stream itself.
        let moved = Error::new(ErrorKind::DeviceChanged);
        stream_failed("test", &moved, &stop, &gone.mic);
        assert_eq!(gone.take(), (false, false));
        let pulled = Error::new(ErrorKind::DeviceNotAvailable);
        stream_failed("test", &pulled, &stop, &gone.speaker);
        assert_eq!(gone.take(), (false, true));
        // Said once; and not of one the call left.
        assert_eq!(gone.take(), (false, false));
        stop.store(true, Ordering::Relaxed);
        stream_failed("test", &pulled, &stop, &gone.speaker);
        assert_eq!(gone.take(), (false, false));
    }

    #[test]
    fn a_wanted_device_reads_from_the_app() {
        let wanted: Wanted = serde_json::from_str(
            r#"{"id":"\\\\?\\SWD#MMDEVAPI#{0.0.1.00000000}.{abc}","name":"Mic"}"#,
        )
        .unwrap();
        assert!(wanted.id.contains("{0.0.1.00000000}.{abc}"));
        let none: Wanted = serde_json::from_str("{}").unwrap();
        assert!(none.id.is_empty() && none.name.is_empty());
    }

    #[test]
    fn frame_level_reads_silence_and_speech() {
        assert_eq!(frame_level(&[]), 0);
        assert_eq!(frame_level(&[0i16; 960]), 0);
        assert_eq!(frame_level(&[50i16; 960]), 0);
        let speech = frame_level(&[3_000i16; 960]);
        assert!((25..=60).contains(&speech), "speech={speech}");
        assert_eq!(frame_level(&[20_000i16; 960]), 100);
    }
}
