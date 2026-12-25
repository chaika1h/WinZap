//! The others' pictures in a video call. Each one's H.264 is decoded here (by
//! OpenH264, see [`crate::h264`]), turned upright and
//! made Windows' pixels; its newest frame is kept, under the picture's number,
//! for the app to draw when its window is ready to
//! ([`wz_call_frame`](crate::wz_call_frame)). A frame the window was too late
//! for is never drawn: a call shows what is now.

use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use openh264::formats::YUVSource;

use crate::chain::{Chain, Link};
use crate::upright::Upright;

/// Told, on the decoding thread, that the picture of this number has a new
/// frame to draw.
pub type FrameCallback = extern "C" fn(u32);

/// A frame drawn over one that never came is kept back for this long, the last
/// good one standing, till one that stands alone comes: it was asked for.
/// After that a broken picture that moves is better than none.
const KEPT_BACK: Duration = Duration::from_secs(2);

/// No picture of a call is larger than this, either way.
const LARGEST: usize = 4096;

/// The newest frame: upright, premultiplied BGRA, row after row.
#[derive(Default)]
struct Newest {
    width: usize,
    height: usize,
    pixels: Vec<u8>,
}

/// One person's picture, from its [`Decoder`]'s first piece to its last.
struct Picture {
    /// Never used again, and never 0: one that is over is nobody else's.
    number: u32,
    newest: Mutex<Newest>,
    /// The window shows it: in a group call it may have no room for all.
    watched: AtomicBool,
}

impl Picture {
    fn newest(&self) -> MutexGuard<'_, Newest> {
        self.newest.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

static PICTURES: Mutex<Vec<Arc<Picture>>> = Mutex::new(Vec::new());
static MADE: AtomicU32 = AtomicU32::new(0);
static TELL: Mutex<Option<FrameCallback>> = Mutex::new(None);
/// The window shows pictures (it isn't minimized, or a small bar).
static WATCHED: AtomicBool = AtomicBool::new(true);

fn pictures() -> MutexGuard<'static, Vec<Arc<Picture>>> {
    PICTURES.lock().unwrap_or_else(PoisonError::into_inner)
}

/// None once it is over.
fn picture(number: u32) -> Option<Arc<Picture>> {
    let pictures = pictures();
    pictures.iter().find(|one| one.number == number).cloned()
}

pub(crate) fn tell(callback: FrameCallback) {
    *TELL.lock().unwrap_or_else(PoisonError::into_inner) = Some(callback);
}

/// Whether the picture of this number is looked at; with 0, whether any is.
pub(crate) fn watch(number: u32, watched: bool) {
    if number == 0 {
        WATCHED.store(watched, Ordering::Relaxed);
    } else if let Some(picture) = picture(number) {
        picture.watched.store(watched, Ordering::Relaxed);
    }
}

/// A picture's newest frame: its size (0 with none), and its pixels in `out`
/// when that is their size.
pub(crate) fn take(number: u32, out: &mut [u8]) -> (usize, usize) {
    let Some(picture) = picture(number) else {
        return (0, 0);
    };
    let newest = picture.newest();
    if !newest.pixels.is_empty() && out.len() == newest.pixels.len() {
        out.copy_from_slice(&newest.pixels);
    }
    (newest.width, newest.height)
}

/// What came of a piece of the picture.
#[derive(Debug, PartialEq, Eq)]
pub(crate) enum Seen {
    /// A frame, this wide and high (upright).
    Frame(usize, usize),
    /// A frame turned another way than the ones before, which may be for a
    /// moment only: not drawn (see [`Upright`]).
    Turning,
    /// Nothing to show yet.
    Nothing,
    /// A frame that isn't right: one it is drawn over never came. Kept back
    /// at first, then `shown` (see [`KEPT_BACK`]).
    Broken { shown: bool },
    /// It can't be told without one that was lost: nothing more till a
    /// frame that stands alone.
    Lost,
}

/// Decodes one person's picture, piece after piece.
pub(crate) struct Decoder {
    /// None till its first piece, and while there is nothing to read it with.
    h264: Option<openh264::decoder::Decoder>,
    /// It can't be read, now or later.
    hopeless: bool,
    /// Waiting for a frame that stands alone (at first, and after a loss).
    waiting: bool,
    chain: Chain,
    /// Since when its frames aren't right, though the decoder says nothing.
    broken: Option<Instant>,
    upright: Upright,
    turned: [Vec<u8>; 3],
    pixels: Vec<u8>,
    picture: Arc<Picture>,
}

impl Drop for Decoder {
    /// Its picture is over: there is no frame of it to draw any more.
    fn drop(&mut self) {
        pictures().retain(|one| one.number != self.picture.number);
    }
}

impl Decoder {
    /// For a new picture, with a number of its own.
    pub fn new() -> Self {
        let picture = Arc::new(Picture {
            number: MADE.fetch_add(1, Ordering::Relaxed) + 1,
            newest: Mutex::default(),
            watched: AtomicBool::new(true),
        });
        pictures().push(picture.clone());
        Self {
            h264: None,
            hopeless: false,
            picture,
            waiting: true,
            chain: Chain::default(),
            broken: None,
            upright: Upright::default(),
            turned: Default::default(),
            pixels: Vec::new(),
        }
    }

    /// What its frames are asked for by.
    pub fn number(&self) -> u32 {
        self.picture.number
    }

    /// Whether the window shows it: else there is no need to decode it.
    pub fn is_watched(&self) -> bool {
        WATCHED.load(Ordering::Relaxed) && self.picture.watched.load(Ordering::Relaxed)
    }

    /// Pieces were left out: what follows needs a frame that stands alone.
    pub fn skipped(&mut self) {
        self.waiting = true;
        self.upright.begins_anew();
    }

    /// How often the picture was turned for a moment only since this was last
    /// asked, and for how many frames.
    pub fn moments(&mut self) -> (u32, u32) {
        self.upright.moments()
    }

    /// The next piece (`alone`: the library says it stands alone, which it
    /// says of a stream's parameters too). Its frame, turned upright
    /// from `orientation` (WhatsApp's rotation bits: quarter turns to the
    /// left), is the newest one, unless `draw` says a newer one is waiting.
    pub fn next(&mut self, piece: &[u8], alone: bool, orientation: u8, draw: bool) -> Seen {
        let link = self.chain.next(piece);
        if self.h264.is_none() && !self.hopeless {
            match crate::h264::decoder() {
                Ok(h264) => self.h264 = h264,
                Err(error) => {
                    log::warn!("call: no H.264 decoder: {error}");
                    self.hopeless = true;
                }
            }
        }
        let Some(h264) = &mut self.h264 else {
            // Not there yet: nothing to ask for before it is.
            return Seen::Nothing;
        };
        if self.waiting && !alone {
            return Seen::Lost;
        }
        match link {
            Link::Alone => self.broken = None,
            Link::Broken => {
                self.broken.get_or_insert_with(Instant::now);
            }
            Link::Follows | Link::NoFrame => {}
        }
        let frame = match h264.decode(piece) {
            Ok(Some(frame)) => frame,
            // Parameters by themselves: the frame they are for may be lost
            // yet, so whatever was waited for still is.
            Ok(None) if link == Link::NoFrame => return Seen::Nothing,
            Ok(None) => {
                // A frame that comes to nothing has lost a part.
                self.waiting = true;
                return Seen::Lost;
            }
            Err(_) => {
                self.waiting = true;
                return Seen::Lost;
            }
        };
        self.waiting = false;
        let (width, height) = frame.dimensions();
        let (width, height) = (width & !1, height & !1);
        if width == 0 || height == 0 || width > LARGEST || height > LARGEST {
            return Seen::Nothing;
        }
        let turns = orientation & 3;
        let follows = self.upright.follows(turns, Instant::now());
        let sideways = turns % 2 == 1;
        let (shown_width, shown_height) = if sideways {
            (height, width)
        } else {
            (width, height)
        };
        let seen = match self.broken {
            Some(since) => Seen::Broken {
                shown: since.elapsed() >= KEPT_BACK,
            },
            None if !follows => Seen::Turning,
            None => Seen::Frame(shown_width, shown_height),
        };
        if !draw || !follows || seen == (Seen::Broken { shown: false }) {
            return seen;
        }
        let (y_stride, u_stride, v_stride) = frame.strides();
        let planes = [
            (frame.y(), y_stride, width, height),
            (frame.u(), u_stride, width / 2, height / 2),
            (frame.v(), v_stride, width / 2, height / 2),
        ];
        self.pixels.resize(width * height * 4, 0);
        if turns == 0 {
            let [y, u, v] = planes.map(|(plane, stride, ..)| (plane, stride));
            to_bgra(y, u, v, shown_width, &mut self.pixels);
        } else {
            for ((plane, stride, width, height), out) in planes.into_iter().zip(&mut self.turned) {
                turn(plane, stride, width, height, turns, out);
            }
            let [y, u, v] = &self.turned;
            let half = shown_width / 2;
            to_bgra(
                (y, shown_width),
                (u, half),
                (v, half),
                shown_width,
                &mut self.pixels,
            );
        }
        {
            // The one before is what the next is written over.
            let mut newest = self.picture.newest();
            std::mem::swap(&mut newest.pixels, &mut self.pixels);
            newest.width = shown_width;
            newest.height = shown_height;
        }
        let tell = *TELL.lock().unwrap_or_else(PoisonError::into_inner);
        if let Some(tell) = tell {
            tell(self.picture.number);
        }
        seen
    }
}

/// A plane turned by quarter turns to the left, without gaps between rows.
fn turn(plane: &[u8], stride: usize, width: usize, height: usize, turns: u8, out: &mut Vec<u8>) {
    /// Small squares at a time, which a processor turns at once.
    const SQUARE: usize = 8;
    out.resize(width * height, 0);
    if turns == 2 {
        for (row, out) in out.chunks_exact_mut(width).rev().enumerate() {
            let row = &plane[row * stride..][..width];
            for (to, from) in out.iter_mut().zip(row.iter().rev()) {
                *to = *from;
            }
        }
        return;
    }
    // Where a pixel goes: its column is a row now, its row a column.
    let place = |x: usize, y: usize| {
        if turns == 1 {
            (width - 1 - x) * height + y
        } else {
            x * height + (height - 1 - y)
        }
    };
    let (whole_width, whole_height) = (width / SQUARE * SQUARE, height / SQUARE * SQUARE);
    for top in (0..whole_height).step_by(SQUARE) {
        for left in (0..whole_width).step_by(SQUARE) {
            let mut square = [[0u8; SQUARE]; SQUARE];
            for (row, square) in square.iter_mut().enumerate() {
                square.copy_from_slice(&plane[(top + row) * stride + left..][..SQUARE]);
            }
            if turns == 3 {
                square.reverse();
            }
            let mut turned = [[0u8; SQUARE]; SQUARE];
            for (column, turned) in turned.iter_mut().enumerate() {
                for (row, turned) in turned.iter_mut().enumerate() {
                    *turned = square[row][column];
                }
            }
            let first = if turns == 1 { top } else { top + SQUARE - 1 };
            for (column, turned) in turned.iter().enumerate() {
                out[place(left + column, first)..][..SQUARE].copy_from_slice(turned);
            }
        }
    }
    // What is left at the edges.
    for y in 0..height {
        let from = if y < whole_height { whole_width } else { 0 };
        for x in from..width {
            out[place(x, y)] = plane[y * stride + x];
        }
    }
}

/// Y, U and V (each with its rows' length) as BGRA: BT.601 with the video
/// range (16 to 235), as phones' cameras send. In 16-bit steps (sixty-fourths,
/// at most one shade off), which processors do many of at once: this is run
/// on every pixel of a call.
fn to_bgra(
    (y, y_stride): (&[u8], usize),
    (u, u_stride): (&[u8], usize),
    (v, v_stride): (&[u8], usize),
    width: usize,
    out: &mut [u8],
) {
    // What a row's color adds to its light; two rows share one.
    let mut red = vec![0i16; width];
    let mut green = vec![0i16; width];
    let mut blue = vec![0i16; width];
    for (row, out) in out.chunks_exact_mut(width * 4).enumerate() {
        if row % 2 == 0 {
            let u = &u[row / 2 * u_stride..][..width / 2];
            let v = &v[row / 2 * v_stride..][..width / 2];
            let two = red
                .chunks_exact_mut(2)
                .zip(green.chunks_exact_mut(2))
                .zip(blue.chunks_exact_mut(2));
            for (((red, green), blue), (u, v)) in two.zip(u.iter().zip(v)) {
                let (u, v) = (i16::from(*u) - 128, i16::from(*v) - 128);
                red.fill(102 * v + 32);
                green.fill(-25 * u - 52 * v + 32);
                blue.fill(129 * u + 32);
            }
        }
        let y = &y[row * y_stride..][..width];
        let colors = red.iter().zip(&green).zip(&blue);
        for (out, (y, ((red, green), blue))) in out.chunks_exact_mut(4).zip(y.iter().zip(colors)) {
            let light = i16::from(*y) - 16;
            let light = 74 * light + light / 2;
            let shade = |color: i16| (light.saturating_add(color) >> 6).clamp(0, 255) as u32;
            let pixel = 0xFF00_0000 | shade(*red) << 16 | shade(*green) << 8 | shade(*blue);
            out.copy_from_slice(&pixel.to_le_bytes());
        }
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use openh264::encoder::Encoder;
    use openh264::formats::YUVBuffer;

    use super::*;

    /// The newest frame is one for the whole program: a test at a time.
    pub(crate) static ALONE: Mutex<()> = Mutex::new(());

    /// Red, green, blue and white.
    pub(crate) const COLORS: [[u8; 3]; 4] = [
        [82, 90, 240],
        [145, 54, 34],
        [41, 240, 110],
        [235, 128, 128],
    ];

    /// A picture of four quarters in those colors, from its top left as one
    /// reads.
    fn quarters(width: usize, height: usize) -> YUVBuffer {
        let color = |x: usize, y: usize, width: usize, height: usize, part: usize| {
            COLORS[usize::from(y >= height / 2) * 2 + usize::from(x >= width / 2)][part]
        };
        let mut planes = Vec::with_capacity(width * height * 3 / 2);
        for (part, (width, height)) in [
            (width, height),
            (width / 2, height / 2),
            (width / 2, height / 2),
        ]
        .into_iter()
        .enumerate()
        {
            for y in 0..height {
                planes.extend((0..width).map(|x| color(x, y, width, height, part)));
            }
        }
        YUVBuffer::from_vec(planes, width, height)
    }

    /// `count` pieces of a call's picture, the first standing alone.
    pub(crate) fn pieces(width: usize, height: usize, count: usize) -> Vec<Vec<u8>> {
        let mut encoder = Encoder::new().unwrap();
        let picture = quarters(width, height);
        (0..count)
            .map(|_| encoder.encode(&picture).unwrap().to_vec())
            .collect()
    }

    /// The newest frame of the picture that began last.
    pub(crate) fn take(out: &mut [u8]) -> (usize, usize) {
        let last = pictures().last().map_or(0, |one| one.number);
        super::take(last, out)
    }

    /// The colors in the middle of the newest frame's quarters, by letter.
    pub(crate) fn colors() -> String {
        let (width, height) = take(&mut []);
        let mut pixels = vec![0; width * height * 4];
        take(&mut pixels);
        [(1, 1), (3, 1), (1, 3), (3, 3)]
            .map(|(x, y)| {
                let at = (height * y / 4 * width + width * x / 4) * 4;
                match pixels[at..at + 4] {
                    [0..60, 0..60, 200..=255, 255] => 'r',
                    [0..60, 200..=255, 0..60, 255] => 'g',
                    [200..=255, 0..60, 0..60, 255] => 'b',
                    [230..=255, 230..=255, 230..=255, 255] => 'w',
                    [0..30, 0..30, 0..30, 255] => 'k',
                    _ => '?',
                }
            })
            .iter()
            .collect()
    }

    #[test]
    fn a_calls_picture_is_shown_upright() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let piece = &pieces(320, 180, 1)[0];
        for (orientation, size, expected) in [
            (0, (320, 180), "rgbw"),
            (1, (180, 320), "gwrb"),
            (2, (320, 180), "wbgr"),
            (3, (180, 320), "brwg"),
        ] {
            let mut decoder = Decoder::new();
            assert_eq!(
                decoder.next(piece, true, orientation, true),
                Seen::Frame(size.0, size.1)
            );
            assert_eq!(take(&mut []), size);
            assert_eq!(colors(), expected, "turned {orientation}");
        }
        assert_eq!(take(&mut []), (0, 0));
    }

    /// Nine pieces as a phone sends them (one alone, seven each drawn over the
    /// one before, one alone), whose stream allows frames to be missing.
    fn a_phones_pieces() -> Vec<Vec<u8>> {
        let mut pieces: Vec<Vec<u8>> = Vec::new();
        for nal in openh264::nal_units(include_bytes!("testdata/skipping.h264")) {
            // Each begins with an access unit delimiter.
            if nal[nal.iter().position(|byte| *byte == 1).unwrap() + 1] & 31 == 9 {
                pieces.push(Vec::new());
            }
            pieces.last_mut().unwrap().extend_from_slice(nal);
        }
        assert_eq!(pieces.len(), 9);
        pieces
    }

    #[test]
    fn a_frame_over_one_that_never_came_is_kept_back() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let pieces = a_phones_pieces();
        let pixels = || {
            let (width, height) = take(&mut []);
            let mut pixels = vec![0; width * height * 4];
            take(&mut pixels);
            pixels
        };
        let mut decoder = Decoder::new();
        let mut right = Vec::new();
        for (at, piece) in pieces.iter().enumerate() {
            let seen = decoder.next(piece, matches!(at, 0 | 8), 0, true);
            assert_eq!(seen, Seen::Frame(96, 64), "{at}");
            right.push(pixels());
        }
        // The fourth is lost. The decoder itself would go on over the third.
        let mut decoder = Decoder::new();
        for (at, piece) in pieces.iter().enumerate().filter(|(at, _)| *at != 3) {
            let seen = decoder.next(piece, matches!(at, 0 | 8), 0, true);
            if (4..8).contains(&at) {
                assert_eq!(seen, Seen::Broken { shown: false }, "{at}");
                assert!(pixels() == right[2], "{at}: the last good one stands");
            } else {
                assert_eq!(seen, Seen::Frame(96, 64), "{at}");
                assert!(pixels() == right[at], "{at}");
            }
        }
        // None that stands alone for long: shown as it is, still not right.
        let mut decoder = Decoder::new();
        for at in [0, 1, 2, 4] {
            decoder.next(&pieces[at], at == 0, 0, true);
        }
        decoder.broken = Instant::now().checked_sub(KEPT_BACK);
        assert_eq!(
            decoder.next(&pieces[5], false, 0, true),
            Seen::Broken { shown: true }
        );
        assert!(pixels() != right[2] && pixels() != right[5]);
    }

    #[test]
    fn a_plane_is_turned_pixel_by_pixel() {
        let (width, height, stride) = (21, 18, 32);
        let plane: Vec<u8> = (0..stride * height)
            .map(|at| (at * 7 % 251) as u8)
            .collect();
        for turns in 1..4 {
            let mut turned = Vec::new();
            turn(&plane, stride, width, height, turns, &mut turned);
            assert_eq!(turned.len(), width * height);
            for y in 0..height {
                for x in 0..width {
                    let at = match turns {
                        1 => (width - 1 - x) * height + y,
                        2 => (height - 1 - y) * width + width - 1 - x,
                        _ => x * height + height - 1 - y,
                    };
                    assert_eq!(
                        turned[at],
                        plane[y * stride + x],
                        "turned {turns}: {x}, {y}"
                    );
                }
            }
        }
    }

    #[test]
    fn a_calls_colors_are_right_to_a_shade() {
        // Every light, with a spread of colors: as exact sums give them.
        for u in (0..=255u8).step_by(15) {
            for v in (0..=255u8).step_by(15) {
                let light: Vec<u8> = (0..=255).chain(0..=255).collect();
                let mut out = vec![0; 256 * 2 * 4];
                to_bgra(
                    (&light, 256),
                    (&[u; 128], 128),
                    (&[v; 128], 128),
                    256,
                    &mut out,
                );
                for (at, pixel) in out.chunks_exact(4).enumerate() {
                    let y = 1.164_062_5 * ((at % 256) as f32 - 16.0);
                    let (u, v) = (f32::from(u) - 128.0, f32::from(v) - 128.0);
                    let exact = [
                        y + 2.015_625 * u,
                        y - 0.390_625 * u - 0.812_5 * v,
                        y + 1.597_656 * v,
                    ];
                    for (got, exact) in pixel.iter().zip(exact) {
                        let off = f32::from(*got) - exact.clamp(0.0, 255.0);
                        assert!(off.abs() <= 1.6, "{at}: {got}, not {exact}");
                    }
                    assert_eq!(pixel[3], 255);
                }
            }
        }
    }

    #[test]
    fn a_picture_with_a_loss_waits_for_one_that_stands_alone() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let pieces = pieces(320, 180, 4);
        let mut decoder = Decoder::new();
        // Come in the middle of it.
        assert_eq!(decoder.next(&pieces[1], false, 0, true), Seen::Lost);
        assert_eq!(
            decoder.next(&pieces[0], true, 0, true),
            Seen::Frame(320, 180)
        );
        assert_eq!(
            decoder.next(&pieces[1], false, 0, true),
            Seen::Frame(320, 180)
        );
        decoder.skipped();
        assert_eq!(decoder.next(&pieces[3], false, 0, true), Seen::Lost);
        // Nonsense isn't a picture, nor the end of it.
        assert_ne!(
            decoder.next(&[0, 0, 0, 1, 0x65, 9, 9, 9], true, 0, true),
            Seen::Frame(320, 180)
        );
        // The phone turned its quality down: smaller from here on.
        let smaller = tests::pieces(160, 90, 2);
        assert_eq!(
            decoder.next(&smaller[0], true, 0, true),
            Seen::Frame(160, 90)
        );
        assert_eq!(
            decoder.next(&smaller[1], false, 0, true),
            Seen::Frame(160, 90)
        );
        assert_eq!(colors(), "rgbw");
    }

    #[test]
    fn parameters_alone_dont_end_the_waiting() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let pieces = pieces(320, 180, 4);
        let slice = openh264::nal_units(&pieces[0])
            .position(|nal| nal[nal.iter().position(|byte| *byte == 1).unwrap() + 1] & 31 == 5)
            .unwrap();
        let halves: Vec<&[u8]> = openh264::nal_units(&pieces[0]).collect();
        let (parameters, frame) = (halves[..slice].concat(), halves[slice..].concat());
        let mut decoder = Decoder::new();
        // The library takes them for a keyframe. Theirs is lost.
        assert_eq!(decoder.next(&parameters, true, 0, true), Seen::Nothing);
        assert_eq!(decoder.next(&pieces[1], false, 0, true), Seen::Lost);
        assert_eq!(decoder.next(&parameters, true, 0, true), Seen::Nothing);
        assert_eq!(decoder.next(&frame, true, 0, true), Seen::Frame(320, 180));
        // While all is well they are nothing to wait after.
        assert_eq!(decoder.next(&parameters, true, 0, true), Seen::Nothing);
        assert_eq!(
            decoder.next(&pieces[1], false, 0, true),
            Seen::Frame(320, 180)
        );
        // Nor do they mend a picture that isn't right.
        decoder.broken = Some(Instant::now());
        decoder.next(&parameters, true, 0, true);
        assert_eq!(
            decoder.next(&pieces[2], false, 0, true),
            Seen::Broken { shown: false }
        );
    }

    #[test]
    fn each_persons_picture_is_kept_by_itself() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let (one, other) = (pieces(320, 180, 2), pieces(160, 90, 1));
        let mut first = Decoder::new();
        let mut second = Decoder::new();
        first.next(&one[0], true, 0, true);
        second.next(&other[0], true, 1, true);
        first.next(&one[1], false, 0, true);
        let (a, b) = (first.number(), second.number());
        assert_eq!(super::take(a, &mut []), (320, 180));
        assert_eq!(super::take(b, &mut []), (90, 160));
        assert_eq!(super::take(0, &mut []), (0, 0));
        // Room for one of them only, then for none.
        watch(b, false);
        assert_eq!((first.is_watched(), second.is_watched()), (true, false));
        watch(b, true);
        watch(0, false);
        assert_eq!((first.is_watched(), second.is_watched()), (false, false));
        watch(0, true);
        assert_eq!((first.is_watched(), second.is_watched()), (true, true));
        // One is over: the other stays, and the next is nobody's before.
        drop(first);
        assert_eq!(super::take(a, &mut []), (0, 0));
        assert_eq!(super::take(b, &mut []), (90, 160));
        let next = Decoder::new().number();
        assert!(next != a && next != b);
        assert_eq!(super::take(next, &mut []), (0, 0));
    }

    #[test]
    fn a_frame_on_its_side_for_a_moment_is_not_drawn() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let pieces = pieces(320, 180, 5);
        let mut decoder = Decoder::new();
        let upright = Seen::Frame(180, 320);
        assert_eq!(decoder.next(&pieces[0], true, 1, true), upright);
        // Long enough to be how the picture is.
        std::thread::sleep(Duration::from_millis(300));
        assert_eq!(decoder.next(&pieces[1], false, 1, true), upright);
        assert_eq!(decoder.next(&pieces[2], false, 0, true), Seen::Turning);
        assert_eq!((take(&mut []), colors().as_str()), ((180, 320), "gwrb"));
        assert_eq!(decoder.next(&pieces[3], false, 1, true), upright);
        assert_eq!(decoder.moments(), (1, 1));
        // Their camera off and on: turned as it comes.
        decoder.skipped();
        assert_eq!(
            decoder.next(&pieces[0], true, 0, true),
            Seen::Frame(320, 180)
        );
    }

    /// How long a frame takes: `cargo test --release -- --ignored picture_takes --nocapture`.
    #[test]
    #[ignore = "a measurement"]
    fn a_picture_takes() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let pieces = pieces(1280, 720, 60);
        for orientation in 0..4 {
            let mut decoder = Decoder::new();
            for draw in [false, true] {
                let began = std::time::Instant::now();
                for (at, piece) in pieces.iter().enumerate() {
                    decoder.next(piece, at == 0, orientation, draw);
                }
                println!(
                    "turned {orientation}, drawn {draw}: {:?} each",
                    began.elapsed() / 60
                );
            }
        }
    }
}
