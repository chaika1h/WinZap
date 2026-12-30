//! What a video call sends of us: our own camera, or our screen. The app opens
//! either and gives its frames here as they come
//! ([`wz_camera_frame`](crate::wz_camera_frame),
//! [`wz_screen_frame`](crate::wz_screen_frame)); only the newest is kept, for
//! the call's own thread to take when it is ready for one. A frame is made as
//! small as the call bears and becomes H.264 (by OpenH264, as the other side's
//! picture is read: see [`crate::picture`]).

use std::sync::{Condvar, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use openh264::encoder::{
    BitRate, Complexity, EncoderConfig, FrameRate, FrameType, IntraFramePeriod, Level, Profile,
    RateControlMode, UsageType,
};
use openh264::formats::YUVSource;

/// No frame is larger than this, either way...
const LARGEST: usize = 4096;
/// ...or smaller: its colors, half its size, need two rows and two columns to
/// be made smaller.
const SMALLEST: usize = 4;
/// What a pixel of the picture is given each second. At twenty frames a
/// second that is 1.8 Mbit/s for 1280x720, as WhatsApp's own.
const BITS_FOR_A_PIXEL: usize = 2;
/// A screen's, for two pixels: 3.1 Mbit/s for 1920x1080. That is seldom taken:
/// most of a screen stands still, and of what moves (a page scrolled) only
/// where it went is told. But a page full of text is 300 kB when it is first
/// seen, and with less to go by, OpenH264 leaves out a second's frames after it.
const BITS_FOR_TWO_OF_A_SCREEN: usize = 3;

/// A frame as cameras give it (NV12): the light, then the colors at half its
/// size, two by two, all without gaps between rows.
#[derive(Default)]
pub(crate) struct Frame {
    pub width: usize,
    pub height: usize,
    pub pixels: Vec<u8>,
    pub at: Option<Instant>,
    /// Of our screen, not of our camera.
    pub screen: bool,
}

/// The newest frame, till it is taken.
struct Newest {
    frame: Frame,
    fresh: bool,
    /// A call is there to take it.
    wanted: bool,
}

static NEWEST: Mutex<Newest> = Mutex::new(Newest {
    frame: Frame {
        width: 0,
        height: 0,
        pixels: Vec::new(),
        at: None,
        screen: false,
    },
    fresh: false,
    wanted: false,
});
static CAME: Condvar = Condvar::new();

fn newest() -> MutexGuard<'static, Newest> {
    NEWEST.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Whether a call takes our frames. What was there is forgotten.
pub(crate) fn want(wanted: bool) {
    let mut newest = newest();
    newest.wanted = wanted;
    newest.fresh = false;
    newest.frame = Frame::default();
    CAME.notify_all();
}

/// A new frame of the camera (`width` × `height`, both even): its light and
/// its colors, each with its rows' length; taken `age` ago.
pub(crate) fn give(
    (light, light_stride): (&[u8], usize),
    (colors, colors_stride): (&[u8], usize),
    width: usize,
    height: usize,
    age: Duration,
) {
    let holds =
        |plane: &[u8], stride: usize, rows: usize| plane.len() >= stride * (rows - 1) + width;
    if !can_be_sent(width, height)
        || light_stride < width
        || colors_stride < width
        || !holds(light, light_stride, height)
        || !holds(colors, colors_stride, height / 2)
    {
        return;
    }
    put(width, height, false, age, |pixels| {
        pixels.clear();
        for (plane, stride, rows) in [
            (light, light_stride, height),
            (colors, colors_stride, height / 2),
        ] {
            if stride == width {
                pixels.extend_from_slice(&plane[..width * rows]);
            } else {
                for row in 0..rows {
                    pixels.extend_from_slice(&plane[row * stride..][..width]);
                }
            }
        }
    });
}

/// A new frame of our screen (`width` × `height`, both even), as Windows draws
/// it: blue, green, red and nothing, in rows of `stride` bytes.
pub(crate) fn give_screen(screen: &[u8], stride: usize, width: usize, height: usize) {
    if !can_be_sent(width, height)
        || stride < width * 4
        || screen.len() < stride * (height - 1) + width * 4
    {
        return;
    }
    put(width, height, true, Duration::ZERO, |pixels| {
        to_nv12(screen, stride, width, height, pixels);
    });
}

fn can_be_sent(width: usize, height: usize) -> bool {
    let fine = |size: usize| (SMALLEST..=LARGEST).contains(&size) && size % 2 == 0;
    fine(width) && fine(height)
}

/// The newest frame from now on: its pixels are what `fill` makes of the
/// buffer, which has those of one before.
fn put(width: usize, height: usize, screen: bool, age: Duration, fill: impl FnOnce(&mut Vec<u8>)) {
    let mut newest = newest();
    if !newest.wanted {
        return;
    }
    let frame = &mut newest.frame;
    frame.width = width;
    frame.height = height;
    frame.screen = screen;
    frame.at = Instant::now().checked_sub(age);
    fill(&mut frame.pixels);
    newest.fresh = true;
    CAME.notify_all();
}

/// A screen's pixels as a camera would give them (BT.601, what
/// [`crate::picture`] reads): the light of each, and a color for four.
fn to_nv12(screen: &[u8], stride: usize, width: usize, height: usize, out: &mut Vec<u8>) {
    out.resize(width * height * 3 / 2, 0);
    let (light, colors) = out.split_at_mut(width * height);
    let row = |at: usize| &screen[at * stride..][..width * 4];
    for (at, out) in light.chunks_exact_mut(width).enumerate() {
        for (out, pixel) in out.iter_mut().zip(row(at).chunks_exact(4)) {
            let [b, g, r] = [pixel[0], pixel[1], pixel[2]].map(u16::from);
            *out = ((25 * b + 129 * g + 66 * r + 128) >> 8) as u8 + 16;
        }
    }
    for (at, out) in colors.chunks_exact_mut(width).enumerate() {
        let fours = row(at * 2)
            .chunks_exact(8)
            .zip(row(at * 2 + 1).chunks_exact(8));
        for (out, (upper, lower)) in out.chunks_exact_mut(2).zip(fours) {
            let [b, g, r] = [0, 1, 2].map(|at| {
                let four = [upper[at], upper[at + 4], lower[at], lower[at + 4]].map(i16::from);
                (four[0] + four[1] + four[2] + four[3] + 2) >> 2
            });
            out[0] = (((112 * b - 74 * g - 38 * r + 128) >> 8) + 128) as u8;
            out[1] = (((112 * r - 94 * g - 18 * b + 128) >> 8) + 128) as u8;
        }
    }
}

/// Waits for the next frame and puts it in `frame` (what was in it is where
/// a later one goes). False once `over` says so, which is asked again with
/// every frame and every [`want`].
pub(crate) fn next(frame: &mut Frame, over: impl Fn() -> bool) -> bool {
    let mut newest = newest();
    loop {
        if over() {
            return false;
        }
        if newest.fresh {
            newest.fresh = false;
            std::mem::swap(&mut newest.frame, frame);
            return true;
        }
        newest = CAME.wait(newest).unwrap_or_else(PoisonError::into_inner);
    }
}

/// The size a frame gets in a box `long` × `short` (whichever way it is
/// turned): its own shape, never larger than it is, and even.
pub(crate) fn fitted(width: usize, height: usize, long: usize, short: usize) -> (usize, usize) {
    let (most_wide, most_high) = if width >= height {
        (long, short)
    } else {
        (short, long)
    };
    if width <= most_wide && height <= most_high {
        return (width, height);
    }
    // Whichever side is further over its limit says how much smaller it gets.
    let even = |size: usize| ((size + 1) & !1).max(2);
    if width * most_high >= height * most_wide {
        (even(most_wide), even(height * most_wide / width))
    } else {
        (even(width * most_high / height), even(most_high))
    }
}

/// A picture as the encoder takes it: the light, then each color on its own.
#[derive(Default)]
struct Planes {
    width: usize,
    height: usize,
    data: Vec<u8>,
}

impl Planes {
    fn light(&self) -> usize {
        self.width * self.height
    }
}

impl YUVSource for Planes {
    fn dimensions(&self) -> (usize, usize) {
        (self.width, self.height)
    }

    fn strides(&self) -> (usize, usize, usize) {
        (self.width, self.width / 2, self.width / 2)
    }

    fn y(&self) -> &[u8] {
        &self.data[..self.light()]
    }

    fn u(&self) -> &[u8] {
        &self.data[self.light()..][..self.light() / 4]
    }

    fn v(&self) -> &[u8] {
        &self.data[self.light() / 4 * 5..]
    }
}

/// Where each pixel of a shorter row comes from: the one before it in the
/// longer row, and how much of the one after (of 256).
fn places(from: usize, to: usize) -> Vec<(u32, u16)> {
    (0..to)
        .map(|at| {
            // Middle over middle, in 256ths of a pixel.
            let place = ((2 * at + 1) * from * 128 / to).saturating_sub(128);
            let place = place.min((from - 1) * 256);
            let first = (place / 256).min(from.saturating_sub(2));
            (first as u32, (place - first * 256) as u16)
        })
        .collect()
}

/// Makes frames smaller.
#[derive(Default)]
struct Shrink {
    from: (usize, usize),
    to: (usize, usize),
    /// The light's columns and rows, and the colors'.
    places: [Vec<(u32, u16)>; 4],
    row: Vec<u8>,
}

impl Shrink {
    /// `frame` in `out`, `width` × `height`.
    fn run(&mut self, frame: &Frame, width: usize, height: usize, out: &mut Planes) {
        let light = frame.width * frame.height;
        out.width = width;
        out.height = height;
        out.data.resize(width * height * 3 / 2, 0);
        let (y, colors) = out.data.split_at_mut(width * height);
        let (u, v) = colors.split_at_mut(width * height / 4);
        let (from_light, from_colors) = frame.pixels.split_at(light);
        if (width, height) == (frame.width, frame.height) {
            y.copy_from_slice(from_light);
            for ((two, u), v) in from_colors.chunks_exact(2).zip(u).zip(v) {
                *u = two[0];
                *v = two[1];
            }
            return;
        }
        if self.from != (frame.width, frame.height) || self.to != (width, height) {
            self.from = (frame.width, frame.height);
            self.to = (width, height);
            self.places = [
                places(frame.width, width),
                places(frame.height, height),
                places(frame.width / 2, width / 2),
                places(frame.height / 2, height / 2),
            ];
            self.row = vec![0; frame.width];
        }
        let [columns, rows, color_columns, color_rows] = &self.places;
        for (out, place) in y.chunks_exact_mut(width).zip(rows) {
            between(from_light, frame.width, *place, &mut self.row);
            for (out, (first, after)) in out.iter_mut().zip(columns) {
                let two = &self.row[*first as usize..][..2];
                *out = mixed(two[0], two[1], *after);
            }
        }
        let half = width / 2;
        for ((u, v), place) in u
            .chunks_exact_mut(half)
            .zip(v.chunks_exact_mut(half))
            .zip(color_rows)
        {
            between(from_colors, frame.width, *place, &mut self.row);
            for ((u, v), (first, after)) in u.iter_mut().zip(v).zip(color_columns) {
                let two = &self.row[*first as usize * 2..][..4];
                *u = mixed(two[0], two[2], *after);
                *v = mixed(two[1], two[3], *after);
            }
        }
    }
}

fn mixed(one: u8, other: u8, of_other: u16) -> u8 {
    ((u16::from(one) * (256 - of_other) + u16::from(other) * of_other + 128) >> 8) as u8
}

/// A row between two of a plane's.
fn between(plane: &[u8], width: usize, (first, after): (u32, u16), out: &mut [u8]) {
    let rows = &plane[first as usize * width..];
    if after == 0 {
        out.copy_from_slice(&rows[..width]);
        return;
    }
    let (one, other) = rows[..width * 2].split_at(width);
    for ((out, one), other) in out.iter_mut().zip(one).zip(other) {
        *out = mixed(*one, *other, after);
    }
}

/// A frame as it is sent.
pub(crate) struct Piece {
    pub data: Vec<u8>,
    /// It stands alone.
    pub alone: bool,
}

/// What is to be made of a frame.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) struct Make {
    pub width: usize,
    pub height: usize,
    /// Frames a second.
    pub rate: u32,
    /// A screen's: sharp edges and what stands still or is moved as a whole,
    /// where a camera's changes a little everywhere.
    pub screen: bool,
}

impl Make {
    fn config(self) -> EncoderConfig {
        let pixels = self.width * self.height;
        let (usage, bits) = if self.screen {
            let bits = pixels / 2 * BITS_FOR_TWO_OF_A_SCREEN;
            (UsageType::ScreenContentRealTime, bits)
        } else {
            (UsageType::CameraVideoRealTime, pixels * BITS_FOR_A_PIXEL)
        };
        EncoderConfig::new()
            .bitrate(BitRate::from_bps(bits as u32))
            .max_frame_rate(FrameRate::from_hz(self.rate as f32))
            .usage_type(usage)
            .rate_control_mode(RateControlMode::Bitrate)
            .skip_frames(true)
            // OpenH264 has neither for a screen, and would say so each time.
            .adaptive_quantization(!self.screen)
            .background_detection(!self.screen)
            // What every phone reads: WhatsApp's own is this too.
            .profile(Profile::Baseline)
            .level(if pixels > 1280 * 720 {
                Level::Level_4_0
            } else {
                Level::Level_3_1
            })
            .complexity(Complexity::Low)
            .num_threads(1)
            // They ask for one that stands alone when they need it; this is
            // for when their asking is lost as well.
            .intra_frame_period(IntraFramePeriod::from_num_frames(self.rate * 10))
    }
}

/// Makes a call's frames H.264, one after another.
#[derive(Default)]
pub(crate) struct Encoder {
    h264: Option<openh264::encoder::Encoder>,
    makes: Make,
    shrink: Shrink,
    planes: Planes,
}

impl Encoder {
    /// `frame`, as `make` has it; one that stands alone when `alone` asks for
    /// it (and for the first of a size). None when the encoder leaves it out,
    /// to keep within what it may send, and while there is none yet.
    pub fn next(
        &mut self,
        frame: &Frame,
        make: Make,
        since: std::time::Duration,
        alone: bool,
    ) -> Result<Option<Piece>, openh264::Error> {
        if self.makes != make {
            self.h264 = None;
            self.makes = make;
        }
        let h264 = match &mut self.h264 {
            Some(h264) => {
                if alone {
                    h264.force_intra_frame();
                }
                h264
            }
            none => {
                let Some(made) = crate::h264::encoder(make.config())? else {
                    return Ok(None);
                };
                none.insert(made)
            }
        };
        self.shrink
            .run(frame, make.width, make.height, &mut self.planes);
        let at = openh264::Timestamp::from_millis(since.as_millis() as u64);
        let made = h264.encode_at(&self.planes, at)?;
        let alone = matches!(made.frame_type(), FrameType::IDR);
        let data = made.to_vec();
        Ok((!data.is_empty()).then_some(Piece { data, alone }))
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use crate::picture::tests::{ALONE, COLORS, colors};
    use crate::picture::{Decoder, Seen};

    /// A camera's frame of four quarters: red, green, blue and white.
    pub(crate) fn quarters(width: usize, height: usize) -> Frame {
        let color = |x: usize, y: usize, width: usize, height: usize| {
            COLORS[usize::from(y >= height / 2) * 2 + usize::from(x >= width / 2)]
        };
        let mut pixels = Vec::with_capacity(width * height * 3 / 2);
        for y in 0..height {
            pixels.extend((0..width).map(|x| color(x, y, width, height)[0]));
        }
        for y in 0..height / 2 {
            for x in 0..width / 2 {
                let [_, u, v] = color(x, y, width / 2, height / 2);
                pixels.extend([u, v]);
            }
        }
        Frame {
            width,
            height,
            pixels,
            at: Some(Instant::now()),
            screen: false,
        }
    }

    /// Makes pictures as a call does, a camera's and a screen's, and reads
    /// them again, with the OpenH264 that `api` gives.
    pub(crate) fn makes_and_reads(api: impl Fn() -> openh264::OpenH264API) {
        let (width, height) = (1280, 720);
        let mut planes = Planes::default();
        Shrink::default().run(&quarters(width, height), width, height, &mut planes);
        for screen in [false, true] {
            let make = Make {
                width,
                height,
                rate: 20,
                screen,
            };
            let mut encoder =
                openh264::encoder::Encoder::with_api_config(api(), make.config()).unwrap();
            let mut decoder =
                openh264::decoder::Decoder::with_api_config(api(), Default::default()).unwrap();
            let mut seen = 0;
            for at in 0..20 {
                let at = openh264::Timestamp::from_millis(at * 50);
                let piece = encoder.encode_at(&planes, at).unwrap().to_vec();
                if piece.is_empty() {
                    continue;
                }
                let frame = decoder.decode(&piece).unwrap().unwrap();
                assert_eq!(frame.dimensions(), (width, height));
                seen += 1;
                for (quarter, color) in COLORS.iter().enumerate() {
                    let x = width / 4 + quarter % 2 * width / 2;
                    let y = height / 4 + quarter / 2 * height / 2;
                    let (light, ..) = frame.strides();
                    let near = frame.y()[y * light + x].abs_diff(color[0]);
                    assert!(near < 8, "{quarter}: {near} off");
                }
            }
            assert!(seen >= 5, "{seen} of 20 (a screen: {screen})");
        }
    }

    #[test]
    fn a_frame_fits_its_box_and_keeps_its_shape() {
        for (size, fits) in [
            ((1280, 720), (960, 540)),
            ((1920, 1080), (960, 540)),
            ((720, 1280), (540, 960)),
            ((640, 480), (640, 480)),
            ((1280, 960), (720, 540)),
            ((2560, 1080), (960, 406)),
            ((320, 240), (320, 240)),
            ((4096, 2), (960, 2)),
        ] {
            assert_eq!(fitted(size.0, size.1, 960, 540), fits, "{size:?}");
        }
    }

    #[test]
    fn a_smaller_frame_looks_the_same() {
        let mut shrink = Shrink::default();
        let mut out = Planes::default();
        // A slope of light and color stays one: no steps, no shift.
        let (width, height) = (640, 360);
        let mut slope = Frame {
            width,
            height,
            ..Frame::default()
        };
        for _ in 0..height {
            slope
                .pixels
                .extend((0..width).map(|x| (x * 255 / (width - 1)) as u8));
        }
        for y in 0..height / 2 {
            for _ in 0..width / 2 {
                let down = (y * 255 / (height / 2 - 1)) as u8;
                slope.pixels.extend([down, 255 - down]);
            }
        }
        for (to_width, to_height) in [(640, 360), (480, 270), (320, 180), (426, 240), (2, 2)] {
            shrink.run(&slope, to_width, to_height, &mut out);
            assert_eq!(out.data.len(), to_width * to_height * 3 / 2);
            let near = |is: u8, should: f64| (f64::from(is) - should).abs() <= 2.0;
            for x in 0..to_width {
                let should = (x as f64 + 0.5) / to_width as f64 * 256.0 - 0.5;
                let is = out.y()[(to_height - 1) * to_width + x];
                assert!(near(is, should), "{to_width}: {x} is {is}, not {should}");
            }
            for y in 0..to_height / 2 {
                let should = (y as f64 + 0.5) / (to_height / 2) as f64 * 256.0 - 0.5;
                let at = y * (to_width / 2);
                assert!(near(out.u()[at], should) && near(out.v()[at], 255.0 - should));
            }
        }
    }

    #[test]
    fn the_smallest_frames_get_smaller_yet() {
        let mut shrink = Shrink::default();
        let mut out = Planes::default();
        for (width, height) in [(4096, SMALLEST), (SMALLEST, 4096), (SMALLEST, SMALLEST)] {
            let (to_width, to_height) = ((width / 4).max(2), (height / 4).max(2));
            shrink.run(&quarters(width, height), to_width, to_height, &mut out);
            assert_eq!(out.data.len(), to_width * to_height * 3 / 2);
            let last = to_width * to_height - 1;
            assert_eq!((out.y()[0], out.y()[last]), (COLORS[0][0], COLORS[3][0]));
        }
    }

    #[test]
    fn what_is_sent_can_be_seen() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let frame = quarters(1280, 720);
        let mut encoder = Encoder::default();
        let mut decoder = Decoder::new();
        let mut alone = Vec::new();
        let sizes = [(1280, 720); 3]
            .into_iter()
            .chain([(960, 540); 3])
            .chain([(480, 270); 4]);
        for (at, size) in sizes.enumerate() {
            let since = Duration::from_millis(50 * at as u64);
            let make = Make {
                width: size.0,
                height: size.1,
                rate: 20,
                screen: false,
            };
            // The last one is asked to stand alone.
            let piece = encoder.next(&frame, make, since, at == 9).unwrap().unwrap();
            // The first of a size, and one asked for, bring what is needed to
            // read them along.
            if piece.alone {
                alone.push(at);
                let kinds: Vec<u8> = piece
                    .data
                    .windows(4)
                    .filter(|bytes| bytes[..3] == [0, 0, 1])
                    .map(|bytes| bytes[3] & 31)
                    .collect();
                assert!(kinds.contains(&7) && kinds.contains(&8), "{kinds:?}");
            }
            let seen = decoder.next(&piece.data, piece.alone, 0, true);
            assert_eq!(seen, Seen::Frame(size.0, size.1));
            assert_eq!(colors(), "rgbw");
        }
        assert_eq!(alone, [0, 3, 6, 9]);
    }

    /// A page on a screen, scrolled `down`: words, or as good as.
    fn desk(width: usize, height: usize, down: usize) -> Vec<u8> {
        let mut pixels = Vec::with_capacity(width * height * 4);
        for y in down..down + height {
            for x in 0..width {
                // Lines of 20, letters of 10, of an alphabet of 30.
                let (line, place) = (y / 20, x / 10);
                let letter = (line * 7 + place * place * 3 + line * place) % 36;
                let shape = (letter + 5) * 2_654_435_761 % 0xFFFF_FFFF;
                let inked = (200..1400).contains(&x)
                    && letter < 30
                    && (4..16).contains(&(y % 20))
                    && (1..9).contains(&(x % 10))
                    && (shape >> ((y % 20 - 4) / 2 * 4 + (x % 10 - 1) / 2)) & 1 == 1;
                pixels.extend(if inked {
                    [40, 40, 40, 0]
                } else {
                    [250, 250, 250, 0]
                });
            }
        }
        pixels
    }

    #[test]
    fn a_screen_can_be_read_and_takes_little() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let (width, height) = (1920, 1080);
        let make = Make {
            width,
            height,
            rate: 15,
            screen: true,
        };
        let mut encoder = Encoder::default();
        let mut decoder = Decoder::new();
        let mut frame = Frame::default();
        let mut sizes = Vec::new();
        let mut last = 0;
        // Still, then scrolled, then still again.
        let downs = [0; 10].into_iter().chain([60, 120, 180, 240, 240, 240]);
        for (at, down) in downs.enumerate() {
            let desk = desk(width, height, down);
            to_nv12(&desk, width * 4, width, height, &mut frame.pixels);
            (frame.width, frame.height) = (width, height);
            let since = Duration::from_millis(66 * at as u64);
            let Some(piece) = encoder.next(&frame, make, since, false).unwrap() else {
                sizes.push(0);
                continue;
            };
            sizes.push(piece.data.len());
            last = down;
            let seen = decoder.next(&piece.data, piece.alone, 0, true);
            assert_eq!(seen, Seen::Frame(width, height));
            if ![0, 11, 15].contains(&at) {
                continue;
            }
            // Ink and paper apart, everywhere.
            let mut got = vec![0; desk.len()];
            crate::picture::tests::take(&mut got);
            let wrong = desk
                .chunks_exact(4)
                .zip(got.chunks_exact(4))
                .filter(|(is, got)| (is[1] > 128) != (got[1] > 128))
                .count();
            assert!(wrong < width * height / 100, "{at}: {wrong} pixels wrong");
        }
        assert_eq!(last, 240, "{sizes:?}");
        // What stands still costs next to nothing, and moving it little: none
        // of that is left out.
        assert!(sizes[15] < sizes[0] / 100, "{sizes:?}");
        assert!(sizes[10..14].iter().all(|size| *size > 0), "{sizes:?}");
        assert!(
            sizes[10..14].iter().sum::<usize>() < sizes[0] / 2,
            "{sizes:?}"
        );
    }

    #[test]
    fn a_screens_colors_are_a_cameras() {
        // Each color a square of two, as a camera would give it.
        for (color, exact) in [
            ([0, 0, 0], [16, 128, 128]),
            ([255, 255, 255], [235, 128, 128]),
            ([0, 0, 255], [82, 90, 240]),
            ([0, 255, 0], [144, 54, 34]),
            ([255, 0, 0], [41, 240, 110]),
            ([128, 128, 128], [126, 128, 128]),
        ] {
            let mut screen = Vec::new();
            for _ in 0..4 {
                screen.extend([color[0], color[1], color[2], 0].repeat(4));
                // Between the rows: not of the picture.
                screen.extend([77; 8]);
            }
            let mut out = Vec::new();
            to_nv12(&screen, 24, 4, 4, &mut out);
            assert_eq!(out[..16], [exact[0]; 16], "{color:?}");
            assert_eq!(out[16..], [exact[1], exact[2]].repeat(4), "{color:?}");
        }
    }

    #[test]
    fn the_newest_frame_is_taken_once() {
        let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
        let quarters = quarters(8, 4);
        let (light, colors) = quarters.pixels.split_at(32);
        let mut frame = Frame::default();
        // Nobody to take it: not kept.
        give((light, 8), (colors, 8), 8, 4, Duration::ZERO);
        assert!(!newest().fresh);
        want(true);
        // With gaps between its rows, as some cameras give them.
        let gaps = |plane: &[u8]| {
            let mut wide = Vec::new();
            for row in plane.chunks(8) {
                wide.extend_from_slice(row);
                wide.extend([9; 5]);
            }
            wide.truncate(wide.len() - 5);
            wide
        };
        give(
            (&gaps(light), 13),
            (&gaps(colors), 13),
            8,
            4,
            Duration::ZERO,
        );
        assert!(next(&mut frame, || false));
        assert_eq!((frame.width, frame.height), (8, 4));
        assert!(frame.pixels == quarters.pixels && frame.at.is_some());
        // Too short, or an odd size: nothing to take.
        give((&light[1..], 8), (colors, 8), 8, 4, Duration::ZERO);
        give((light, 7), (colors, 8), 8, 4, Duration::ZERO);
        give((light, 8), (colors, 8), 7, 4, Duration::ZERO);
        give_screen(&[0; 127], 32, 8, 4);
        give_screen(&[0; 128], 31, 8, 4);
        give_screen(&[0; 128], 32, 8, 3);
        assert!(!newest().fresh);
        // The screen's, where the camera's was.
        give_screen(&[255; 128], 32, 8, 4);
        assert!(next(&mut frame, || false) && frame.screen);
        assert_eq!(frame.pixels[..32], [235; 32]);
        give((light, 8), (colors, 8), 8, 4, Duration::ZERO);
        assert!(next(&mut frame, || false) && !frame.screen);
        // Over while one waits.
        let over = std::sync::atomic::AtomicBool::new(false);
        std::thread::scope(|scope| {
            use std::sync::atomic::Ordering;
            let waits = scope.spawn(|| next(&mut frame, || over.load(Ordering::Relaxed)));
            std::thread::sleep(Duration::from_millis(20));
            over.store(true, Ordering::Relaxed);
            want(false);
            assert!(!waits.join().unwrap());
        });
        assert!(newest().frame.pixels.is_empty());
    }
}
