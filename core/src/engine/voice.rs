//! Voice messages as WhatsApp sends them: Opus in an Ogg file, with the
//! loudness drawn as 64 bars. The app records plain PCM (a WAV file),
//! which is turned into that here; WhatsApp's phones play nothing else
//! as a voice message.

use std::io::Cursor;

use ogg::writing::{PacketWriteEndInfo, PacketWriter};
use opus::{Application, Bitrate, Channels, Decoder, Encoder};

/// Opus always counts in 48 kHz samples; 20 ms frames, as WhatsApp's.
const RATE: u32 = 48_000;
const FRAME: usize = 960;
const BARS: usize = 64;

pub(super) struct Voice {
    pub ogg: Vec<u8>,
    /// 64 values, 0 to 100.
    pub waveform: Vec<u8>,
    pub seconds: u32,
}

/// Whether a file is a WAV recording, by its first bytes.
pub(super) fn is_wav(bytes: &[u8]) -> bool {
    bytes.len() > 12 && &bytes[0..4] == b"RIFF" && &bytes[8..12] == b"WAVE"
}

pub(super) fn encode(wav: &[u8]) -> Result<Voice, String> {
    let (samples, rate) = read_wav(wav)?;
    let samples = resample(&samples, rate);
    if samples.is_empty() {
        return Err("the recording is empty".to_owned());
    }
    let mut encoder =
        Encoder::new(RATE, Channels::Mono, Application::Voip).map_err(|e| e.to_string())?;
    encoder
        .set_bitrate(Bitrate::Bits(32_000))
        .map_err(|e| e.to_string())?;
    let pre_skip = encoder.get_lookahead().map_err(|e| e.to_string())?.max(0) as usize;

    let serial = 0x5741_5a50; // "WAZP"
    let mut writer = PacketWriter::new(Cursor::new(Vec::new()));
    let write = |writer: &mut PacketWriter<'_, Cursor<Vec<u8>>>,
                 packet: Vec<u8>,
                 end: PacketWriteEndInfo,
                 granule: u64| {
        writer
            .write_packet(packet, serial, end, granule)
            .map_err(|e| e.to_string())
    };
    write(
        &mut writer,
        head(pre_skip as u16),
        PacketWriteEndInfo::EndPage,
        0,
    )?;
    write(&mut writer, tags(), PacketWriteEndInfo::EndPage, 0)?;

    // Enough frames that the encoder's look-ahead comes out too; the
    // last page's position cuts the padding off again.
    let total = pre_skip + samples.len();
    let frames = total.div_ceil(FRAME);
    let mut frame = vec![0f32; FRAME];
    let mut packet = vec![0u8; 4000];
    for index in 0..frames {
        frame.fill(0.0);
        let start = index * FRAME;
        if start < samples.len() {
            let end = (start + FRAME).min(samples.len());
            frame[..end - start].copy_from_slice(&samples[start..end]);
        }
        let size = encoder
            .encode_float(&frame, &mut packet)
            .map_err(|e| e.to_string())?;
        let last = index + 1 == frames;
        let granule = if last { total } else { (index + 1) * FRAME } as u64;
        let end = if last {
            PacketWriteEndInfo::EndStream
        } else if (index + 1) % 50 == 0 {
            // A page a second, as other encoders do.
            PacketWriteEndInfo::EndPage
        } else {
            PacketWriteEndInfo::NormalPacket
        };
        write(&mut writer, packet[..size].to_vec(), end, granule)?;
    }
    Ok(Voice {
        ogg: writer.into_inner().into_inner(),
        waveform: waveform(&samples),
        seconds: ((samples.len() as f64 / f64::from(RATE)).round() as u32).max(1),
    })
}

/// The Ogg Opus identification header (RFC 7845): one channel.
fn head(pre_skip: u16) -> Vec<u8> {
    let mut head = b"OpusHead".to_vec();
    head.push(1);
    head.push(1);
    head.extend_from_slice(&pre_skip.to_le_bytes());
    head.extend_from_slice(&RATE.to_le_bytes());
    head.extend_from_slice(&0i16.to_le_bytes());
    head.push(0);
    head
}

fn tags() -> Vec<u8> {
    let vendor = b"WinZap";
    let mut tags = b"OpusTags".to_vec();
    tags.extend_from_slice(&(vendor.len() as u32).to_le_bytes());
    tags.extend_from_slice(vendor);
    tags.extend_from_slice(&0u32.to_le_bytes());
    tags
}

/// The longest that is turned into WAV: a file of a megabyte can hold days of
/// silence, gigabytes of it once decoded.
const LONGEST: u64 = 3 * 3600 * RATE as u64;

/// A voice message (Opus in Ogg) as plain 16-bit WAV, mono, 48 kHz: what
/// Windows can play faster or slower (its Opus player plays at one speed
/// only). Written as it is decoded, never all of it in memory.
pub(super) fn decode(
    ogg: &[u8],
    mut out: impl std::io::Write + std::io::Seek,
) -> Result<(), String> {
    use std::io::SeekFrom;
    fn failed(error: std::io::Error) -> String {
        error.to_string()
    }
    // The last page says where the sound really ends.
    let mut last_granule = 0u64;
    let mut reader = ogg::reading::PacketReader::new(Cursor::new(ogg));
    while let Some(packet) = reader.read_packet().map_err(|e| e.to_string())? {
        last_granule = last_granule.max(packet.absgp_page());
    }

    let mut reader = ogg::reading::PacketReader::new(Cursor::new(ogg));
    let mut decoder: Option<(Decoder, usize)> = None;
    // The encoder's look-ahead, off the front.
    let mut pre_skip = 0u64;
    let mut end = LONGEST;
    let mut written = 0u64;
    let mut frame = vec![0f32; 5760 * 2];
    let mut sound: Vec<u8> = Vec::with_capacity(5760 * 2);
    out.write_all(&wav_head(0)).map_err(failed)?;
    while written < end
        && let Some(packet) = reader.read_packet().map_err(|e| e.to_string())?
    {
        if decoder.is_none() {
            let head = &packet.data;
            if head.len() < 19 || &head[0..8] != b"OpusHead" {
                return Err("not an Opus voice message".to_owned());
            }
            let channels = usize::from(head[9].clamp(1, 2));
            pre_skip = u64::from(u16::from_le_bytes([head[10], head[11]]));
            let said = last_granule.saturating_sub(pre_skip);
            if said > 0 {
                end = said.min(LONGEST);
            }
            let layout = if channels == 2 {
                Channels::Stereo
            } else {
                Channels::Mono
            };
            decoder = Some((
                Decoder::new(RATE, layout).map_err(|e| e.to_string())?,
                channels,
            ));
            continue;
        }
        if packet.data.starts_with(b"OpusTags") {
            continue;
        }
        let Some((decoder, channels)) = decoder.as_mut() else {
            continue;
        };
        let Ok(count) = decoder.decode_float(&packet.data, &mut frame, false) else {
            // A damaged packet: skipped, the rest still plays.
            continue;
        };
        sound.clear();
        for at in 0..count {
            if pre_skip > 0 {
                pre_skip -= 1;
                continue;
            }
            if written == end {
                break;
            }
            let mixed: f32 = (0..*channels)
                .map(|channel| frame[at * *channels + channel])
                .sum();
            let value = ((mixed / *channels as f32).clamp(-1.0, 1.0) * 32767.0).round() as i16;
            sound.extend_from_slice(&value.to_le_bytes());
            written += 1;
        }
        out.write_all(&sound).map_err(failed)?;
    }
    if decoder.is_none() {
        return Err("the voice message is empty".to_owned());
    }
    // How long it is, is known only now.
    out.seek(SeekFrom::Start(0)).map_err(failed)?;
    out.write_all(&wav_head(written)).map_err(failed)?;
    out.flush().map_err(failed)
}

/// What stands before the sound in 16-bit mono WAV at 48 kHz.
fn wav_head(samples: u64) -> Vec<u8> {
    let data = u32::try_from(samples * 2).unwrap_or(u32::MAX - 36);
    let mut out = Vec::with_capacity(44);
    out.extend_from_slice(b"RIFF");
    out.extend_from_slice(&(36 + data).to_le_bytes());
    out.extend_from_slice(b"WAVEfmt ");
    out.extend_from_slice(&16u32.to_le_bytes());
    out.extend_from_slice(&1u16.to_le_bytes());
    out.extend_from_slice(&1u16.to_le_bytes());
    out.extend_from_slice(&RATE.to_le_bytes());
    out.extend_from_slice(&(RATE * 2).to_le_bytes());
    out.extend_from_slice(&2u16.to_le_bytes());
    out.extend_from_slice(&16u16.to_le_bytes());
    out.extend_from_slice(b"data");
    out.extend_from_slice(&data.to_le_bytes());
    out
}

/// A WAV file's sound, mixed down to one channel, -1 to 1, and its rate.
/// Takes 16-bit and 24-bit PCM and 32-bit float, plain or "extensible".
fn read_wav(bytes: &[u8]) -> Result<(Vec<f32>, u32), String> {
    if !is_wav(bytes) {
        return Err("the recording isn't a WAV file".to_owned());
    }
    let u16_at = |at: usize| u16::from_le_bytes([bytes[at], bytes[at + 1]]);
    let u32_at =
        |at: usize| u32::from_le_bytes([bytes[at], bytes[at + 1], bytes[at + 2], bytes[at + 3]]);
    let mut format = None;
    let mut data = None;
    let mut at = 12;
    while at + 8 <= bytes.len() {
        let id = &bytes[at..at + 4];
        let size = u32_at(at + 4) as usize;
        let body = at + 8;
        // A recording still being written can say its data runs on.
        let end = body.saturating_add(size).min(bytes.len());
        match id {
            b"fmt " if end - body >= 16 => {
                let mut tag = u16_at(body);
                if tag == 0xFFFE && end - body >= 26 {
                    tag = u16_at(body + 24);
                }
                format = Some((tag, u16_at(body + 2), u32_at(body + 4), u16_at(body + 14)));
            }
            b"data" => data = Some(&bytes[body..end]),
            _ => {}
        }
        at = body.saturating_add(size).saturating_add(size & 1);
    }
    let (tag, channels, rate, bits) = format.ok_or("the recording has no format")?;
    let data = data.ok_or("the recording has no sound")?;
    let channels = usize::from(channels.max(1));
    let width = usize::from(bits / 8);
    let sample = |chunk: &[u8]| -> f32 {
        match (tag, bits) {
            (1, 16) => f32::from(i16::from_le_bytes([chunk[0], chunk[1]])) / 32768.0,
            (1, 24) => {
                (i32::from_le_bytes([0, chunk[0], chunk[1], chunk[2]]) >> 8) as f32 / 8_388_608.0
            }
            (1, 32) => {
                i32::from_le_bytes([chunk[0], chunk[1], chunk[2], chunk[3]]) as f32
                    / 2_147_483_648.0
            }
            (3, 32) => f32::from_le_bytes([chunk[0], chunk[1], chunk[2], chunk[3]]),
            _ => 0.0,
        }
    };
    if !matches!((tag, bits), (1, 16) | (1, 24) | (1, 32) | (3, 32)) || rate == 0 {
        return Err(format!(
            "the recording's format ({tag}, {bits} bits) isn't one WinZap reads"
        ));
    }
    let samples = data
        .chunks_exact(width * channels)
        .map(|frame| frame.chunks_exact(width).map(sample).sum::<f32>() / channels as f32)
        .collect();
    Ok((samples, rate))
}

/// To 48 kHz, by straight lines between samples: plenty for a voice.
fn resample(samples: &[f32], rate: u32) -> Vec<f32> {
    if rate == RATE || samples.is_empty() {
        return samples.to_vec();
    }
    let length = (samples.len() as u64 * u64::from(RATE) / u64::from(rate)) as usize;
    let step = f64::from(rate) / f64::from(RATE);
    (0..length)
        .map(|index| {
            let at = index as f64 * step;
            let before = at.floor() as usize;
            let after = (before + 1).min(samples.len() - 1);
            let part = (at - before as f64) as f32;
            samples[before] * (1.0 - part) + samples[after] * part
        })
        .collect()
}

/// The 64 bars WhatsApp draws: each the loudness of its stretch, the
/// loudest at 100.
fn waveform(samples: &[f32]) -> Vec<u8> {
    let stretch = samples.len().div_ceil(BARS).max(1);
    let levels: Vec<f32> = (0..BARS)
        .map(|bar| {
            let part = &samples
                [(bar * stretch).min(samples.len())..((bar + 1) * stretch).min(samples.len())];
            if part.is_empty() {
                0.0
            } else {
                (part.iter().map(|value| value * value).sum::<f32>() / part.len() as f32).sqrt()
            }
        })
        .collect();
    let loudest = levels.iter().cloned().fold(0.0f32, f32::max);
    levels
        .iter()
        .map(|level| {
            if loudest > 0.0 {
                (level / loudest * 100.0).round() as u8
            } else {
                0
            }
        })
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn wav(rate: u32, samples: &[i16]) -> Vec<u8> {
        let data: Vec<u8> = samples.iter().flat_map(|s| s.to_le_bytes()).collect();
        let mut out = b"RIFF".to_vec();
        out.extend_from_slice(&(36 + data.len() as u32).to_le_bytes());
        out.extend_from_slice(b"WAVEfmt ");
        out.extend_from_slice(&16u32.to_le_bytes());
        out.extend_from_slice(&1u16.to_le_bytes());
        out.extend_from_slice(&1u16.to_le_bytes());
        out.extend_from_slice(&rate.to_le_bytes());
        out.extend_from_slice(&(rate * 2).to_le_bytes());
        out.extend_from_slice(&2u16.to_le_bytes());
        out.extend_from_slice(&16u16.to_le_bytes());
        out.extend_from_slice(b"data");
        out.extend_from_slice(&(data.len() as u32).to_le_bytes());
        out.extend_from_slice(&data);
        out
    }

    #[test]
    fn a_recording_becomes_ogg_opus_with_bars() {
        // Two seconds of a rising tone at 44.1 kHz.
        let samples: Vec<i16> = (0..88_200)
            .map(|i| ((i as f32 * 0.05).sin() * (i as f32 / 88_200.0) * 20_000.0) as i16)
            .collect();
        let voice = encode(&wav(44_100, &samples)).unwrap();
        assert_eq!(&voice.ogg[0..4], b"OggS");
        assert!(voice.ogg.windows(8).any(|w| w == b"OpusHead"));
        assert_eq!(voice.seconds, 2);
        assert_eq!(voice.waveform.len(), 64);
        assert_eq!(*voice.waveform.iter().max().unwrap(), 100);
        assert!(voice.waveform[0] < voice.waveform[63]);
    }

    #[test]
    fn a_voice_message_decodes_back_to_wav() {
        let samples: Vec<i16> = (0..48_000)
            .map(|at| ((at as f32 / 20.0).sin() * 8000.0) as i16)
            .collect();
        let voice = encode(&wav(48_000, &samples)).unwrap();
        let back = decoded(&voice.ogg);
        assert!(is_wav(&back));
        let (decoded, rate) = read_wav(&back).unwrap();
        assert_eq!(rate, 48_000);
        // About the same length: the look-ahead and padding are cut off.
        assert!(
            (decoded.len() as i64 - 48_000).abs() < 960,
            "{}",
            decoded.len()
        );
    }

    #[test]
    fn the_wav_beside_a_voice_message_is_put_there_whole() {
        let dir = std::env::temp_dir().join(format!("winzap-voice-wav-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("a.ogg");
        std::fs::write(&path, encode(&wav(48_000, &[500; 48_000])).unwrap().ogg).unwrap();
        // Two at once, as when one is played while it is transcribed.
        let made: Vec<String> = std::thread::scope(|scope| {
            [(); 2]
                .map(|_| scope.spawn(|| super::super::voice_wav(path.to_str().unwrap())))
                .map(|made| made.join().unwrap().unwrap())
                .into()
        });
        assert_eq!(made[0], made[1]);
        assert!(is_wav(&std::fs::read(&made[0]).unwrap()));
        // The message and its WAV, no part left behind.
        assert_eq!(std::fs::read_dir(&dir).unwrap().count(), 2);
        std::fs::remove_dir_all(&dir).unwrap();
    }

    fn decoded(ogg: &[u8]) -> Vec<u8> {
        let mut wav = Cursor::new(Vec::new());
        decode(ogg, &mut wav).unwrap();
        wav.into_inner()
    }

    /// A megabyte of the smallest packets is hours and hours of silence.
    #[test]
    fn a_file_that_would_fill_the_memory_ends_where_it_says() {
        use ogg::writing::{PacketWriteEndInfo, PacketWriter};
        let mut file = Vec::new();
        let mut writer = PacketWriter::new(&mut file);
        let page = PacketWriteEndInfo::EndPage;
        writer.write_packet(head(0), 1, page, 0).unwrap();
        writer.write_packet(tags(), 1, page, 0).unwrap();
        // Three frames of 20 ms with nothing in them, a thousand times over,
        // and a last page that says one second.
        for at in 0..1000 {
            let last = at == 999;
            let info = if last {
                PacketWriteEndInfo::EndStream
            } else {
                PacketWriteEndInfo::NormalPacket
            };
            writer
                .write_packet(vec![0x7B, 3], 1, info, if last { 48_000 } else { 0 })
                .unwrap();
        }
        drop(writer);
        let wav = decoded(&file);
        assert_eq!(wav.len(), 44 + 48_000 * 2);
        assert_eq!(wav[40..44], (48_000u32 * 2).to_le_bytes());
        assert_eq!(read_wav(&wav).unwrap().0.len(), 48_000);
    }

    #[test]
    fn not_a_wav_is_refused() {
        assert!(encode(b"not a recording at all").is_err());
    }
}
