//! Whether an H.264 picture's frames follow one another. Most frames only say
//! what changed since the one before. When one is lost, some phones' streams
//! (those that allow gaps in their count of frames) are decoded on as if
//! nothing had happened: every frame after it is drawn over the wrong one,
//! and the picture falls to pieces till one comes that stands alone. The
//! count in each frame's header tells.

use std::collections::HashMap;

/// How a frame stands to those before it.
#[derive(Debug, PartialEq, Eq, Clone, Copy)]
pub(crate) enum Link {
    /// It stands alone.
    Alone,
    /// It follows the one before (or nothing says that it doesn't).
    Follows,
    /// One it is drawn over never came.
    Broken,
    /// Not a frame: a stream's parameters, a note.
    NoFrame,
}

/// What the frames' headers need of the stream's parameters.
#[derive(Clone, Copy)]
struct Stream {
    count_bits: u32,
    order: Order,
    frames_only: bool,
}

#[derive(Clone, Copy)]
enum Order {
    Bits(u32),
    Deltas { always_zero: bool },
    None,
}

#[derive(Clone, Copy)]
struct Picture {
    stream: u32,
    more_order: bool,
}

/// Follows one stream, frame after frame.
#[derive(Default)]
pub(crate) struct Chain {
    streams: HashMap<u32, Stream>,
    pictures: HashMap<u32, Picture>,
    /// The count of the last frame that others may be drawn over.
    last: Option<u32>,
}

impl Chain {
    /// The next access unit, as the decoder gets it.
    pub fn next(&mut self, unit: &[u8]) -> Link {
        for nal in openh264::nal_units(unit) {
            // Past the start code, of three or four bytes.
            let Some(at) = nal.iter().position(|byte| *byte == 1) else {
                continue;
            };
            let Some((&header, body)) = nal[at + 1..].split_first() else {
                continue;
            };
            let (kind, referred) = (header & 31, header >> 5 & 3 != 0);
            match kind {
                7 => {
                    if let Some((id, stream)) = stream(&mut Bits::new(body)) {
                        self.streams.insert(id, stream);
                    }
                }
                8 => {
                    if let Some((id, picture)) = picture(&mut Bits::new(body)) {
                        self.pictures.insert(id, picture);
                    }
                }
                // The first of a frame's slices speaks for them all.
                1 | 5 => return self.frame(kind == 5, referred, &mut Bits::new(body)),
                _ => {}
            }
        }
        Link::NoFrame
    }

    fn frame(&mut self, alone: bool, referred: bool, bits: &mut Bits) -> Link {
        let Some((count, count_bits, chooses)) = self.count(alone, bits) else {
            self.last = None;
            return if alone { Link::Alone } else { Link::Follows };
        };
        let link = match self.last {
            _ if alone => Link::Alone,
            // One that names what it is drawn over may skip those left out on
            // purpose; the decoder knows whether it has the one it names.
            Some(last) if !chooses && (count.wrapping_sub(last) & ((1 << count_bits) - 1)) > 1 => {
                Link::Broken
            }
            _ => Link::Follows,
        };
        if referred {
            self.last = Some(count);
        }
        link
    }

    /// A frame's count, how many bits it has, and whether the frame names the
    /// one it is drawn over. None when its header can't be read.
    fn count(&self, alone: bool, bits: &mut Bits) -> Option<(u32, u32, bool)> {
        bits.number()?;
        let kind = bits.number()? % 5;
        let picture = self.pictures.get(&bits.number()?)?;
        let stream = self.streams.get(&picture.stream)?;
        let count = bits.take(stream.count_bits)?;
        // Interlaced: no phone's camera.
        if !stream.frames_only && bits.take(1)? == 1 {
            return None;
        }
        if alone {
            bits.number()?;
        }
        match stream.order {
            Order::Bits(order) => {
                bits.take(order)?;
                if picture.more_order {
                    bits.number()?;
                }
            }
            Order::Deltas { always_zero: false } => {
                bits.number()?;
                if picture.more_order {
                    bits.number()?;
                }
            }
            Order::Deltas { .. } | Order::None => {}
        }
        let chooses = match kind {
            // Drawn over others: how many, then whether it names them.
            0 | 3 => {
                if bits.take(1)? == 1 {
                    bits.number()?;
                }
                bits.take(1)? == 1
            }
            // Drawn over none, though it isn't said to stand alone; or over
            // frames on both sides, which a call never sends.
            _ => true,
        };
        Some((count, stream.count_bits, chooses))
    }
}

/// The numbers a sequence and a picture header can have in H.264: with no end
/// to them, whoever we call with could fill the memory with headers.
const MOST_STREAM: u32 = 31;
const MOST_PICTURE: u32 = 255;

/// A sequence parameter set (7.3.2.1.1), as far as needed.
fn stream(bits: &mut Bits) -> Option<(u32, Stream)> {
    let profile = bits.take(8)?;
    bits.take(16)?;
    let id = bits.number().filter(|id| *id <= MOST_STREAM)?;
    if matches!(
        profile,
        100 | 110 | 122 | 244 | 44 | 83 | 86 | 118 | 128 | 138 | 139 | 134 | 135
    ) {
        let colors = bits.number()?;
        // Each color a picture of its own: no phone's.
        if colors == 3 && bits.take(1)? == 1 {
            return None;
        }
        bits.number()?;
        bits.number()?;
        bits.take(1)?;
        if bits.take(1)? == 1 {
            for list in 0..if colors == 3 { 12 } else { 8 } {
                if bits.take(1)? == 1 {
                    skip_scaling(bits, if list < 6 { 16 } else { 64 })?;
                }
            }
        }
    }
    let count_bits = bits.number()?.checked_add(4).filter(|bits| *bits <= 16)?;
    let order = match bits.number()? {
        0 => Order::Bits(bits.number()?.checked_add(4).filter(|bits| *bits <= 16)?),
        1 => {
            let always_zero = bits.take(1)? == 1;
            bits.number()?;
            bits.number()?;
            for _ in 0..bits.number()?.min(255) {
                bits.number()?;
            }
            Order::Deltas { always_zero }
        }
        _ => Order::None,
    };
    bits.number()?;
    bits.take(1)?;
    bits.number()?;
    bits.number()?;
    let frames_only = bits.take(1)? == 1;
    Some((
        id,
        Stream {
            count_bits,
            order,
            frames_only,
        },
    ))
}

/// A scaling list (7.3.2.1.1.1), which nothing here needs.
fn skip_scaling(bits: &mut Bits, size: u32) -> Option<()> {
    let (mut last, mut next) = (8i64, 8i64);
    for _ in 0..size {
        if next != 0 {
            next = (last + bits.signed()? + 256).rem_euclid(256);
        }
        if next != 0 {
            last = next;
        }
    }
    Some(())
}

/// A picture parameter set (7.3.2.2), as far as needed.
fn picture(bits: &mut Bits) -> Option<(u32, Picture)> {
    let id = bits.number().filter(|id| *id <= MOST_PICTURE)?;
    let stream = bits.number()?;
    bits.take(1)?;
    let more_order = bits.take(1)? == 1;
    Some((id, Picture { stream, more_order }))
}

/// Reads a NAL's bits, past the bytes put in so that none looks like a start.
struct Bits<'a> {
    bytes: &'a [u8],
    at: usize,
    zeros: u8,
    left: u32,
    byte: u8,
}

impl<'a> Bits<'a> {
    fn new(bytes: &'a [u8]) -> Self {
        Self {
            bytes,
            at: 0,
            zeros: 0,
            left: 0,
            byte: 0,
        }
    }

    fn bit(&mut self) -> Option<u32> {
        if self.left == 0 {
            let mut byte = *self.bytes.get(self.at)?;
            self.at += 1;
            if self.zeros >= 2 && byte == 3 {
                byte = *self.bytes.get(self.at)?;
                self.at += 1;
                self.zeros = 0;
            }
            self.zeros = if byte == 0 {
                self.zeros.saturating_add(1)
            } else {
                0
            };
            self.byte = byte;
            self.left = 8;
        }
        self.left -= 1;
        Some(u32::from(self.byte >> self.left & 1))
    }

    fn take(&mut self, count: u32) -> Option<u32> {
        let mut value = 0;
        for _ in 0..count {
            value = value << 1 | self.bit()?;
        }
        Some(value)
    }

    /// ue(v): the more zeros before it, the longer the number.
    fn number(&mut self) -> Option<u32> {
        let mut zeros = 0;
        while self.bit()? == 0 {
            zeros += 1;
            if zeros > 31 {
                return None;
            }
        }
        Some((1 << zeros) - 1 + self.take(zeros)?)
    }

    /// se(v).
    fn signed(&mut self) -> Option<i64> {
        let number = i64::from(self.number()?);
        Some(if number % 2 == 1 {
            number / 2 + 1
        } else {
            -(number / 2)
        })
    }
}

#[cfg(test)]
mod tests {
    use openh264::encoder::Encoder;
    use openh264::formats::YUVBuffer;

    use super::*;

    #[test]
    fn a_missing_frame_is_told_by_the_next() {
        let mut units: Vec<Vec<u8>> = Vec::new();
        for nal in openh264::nal_units(include_bytes!("testdata/skipping.h264")) {
            // Each begins with an access unit delimiter.
            if nal[nal.iter().position(|byte| *byte == 1).unwrap() + 1] & 31 == 9 {
                units.push(Vec::new());
            }
            units.last_mut().unwrap().extend_from_slice(nal);
        }
        let told = |left_out: &[usize]| {
            let mut chain = Chain::default();
            units
                .iter()
                .enumerate()
                .filter(|(at, _)| !left_out.contains(at))
                .map(|(_, unit)| match chain.next(unit) {
                    Link::Alone => 'A',
                    Link::Follows => 'f',
                    Link::Broken => 'B',
                    Link::NoFrame => '-',
                })
                .collect::<String>()
        };
        assert_eq!(told(&[]), "AfffffffA");
        assert_eq!(told(&[1]), "ABfffffA");
        assert_eq!(told(&[2, 3, 6]), "AfBfBA");
        // The last before one that stands alone is missed by nobody.
        assert_eq!(told(&[7]), "AffffffA");
        // Joined in the middle: nothing to go by yet.
        assert_eq!(told(&[0, 1]), "ffffffA");
    }

    #[test]
    fn a_frame_that_names_what_it_is_drawn_over_is_believed() {
        // OpenH264's frames do (its own decoder refuses one that it can't
        // find): not taken for broken here.
        let mut encoder = Encoder::new().unwrap();
        let mut chain = Chain::default();
        let links: Vec<Link> = (0..4u8)
            .map(|at| YUVBuffer::from_vec(vec![at * 40; 64 * 64 * 3 / 2], 64, 64))
            .map(|picture| encoder.encode(&picture).unwrap().to_vec())
            .enumerate()
            .filter(|(at, _)| *at != 2)
            .map(|(_, unit)| chain.next(&unit))
            .collect();
        assert_eq!(links, [Link::Alone, Link::Follows, Link::Follows]);
    }

    #[test]
    fn broken_off_headers_say_nothing() {
        let whole = include_bytes!("testdata/skipping.h264");
        let mut chain = Chain::default();
        for end in 0..200 {
            let _ = chain.next(&whole[..end]);
            let _ = chain.next(&whole[end..end + 9]);
        }
        assert_eq!(chain.next(&[]), Link::NoFrame);
    }

    #[test]
    fn numbers_are_read_past_the_bytes_put_in() {
        // 1, 010, 00100, then a byte put in after two zeros.
        let mut bits = Bits::new(&[0b1010_0010, 0b0000_0000, 0, 3, 0b0000_0001, 0b1000_0000]);
        assert_eq!(
            (bits.number(), bits.number(), bits.number()),
            (Some(0), Some(1), Some(3))
        );
        assert_eq!(bits.take(23), Some(1));
        assert_eq!(bits.take(1), Some(1));
        assert_eq!(bits.number(), None);
        let mut bits = Bits::new(&[0b0100_1100]);
        assert_eq!((bits.signed(), bits.signed()), (Some(1), Some(-1)));
    }
}
