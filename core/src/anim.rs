//! Animated stickers. WhatsApp's are animated WebP, of which Windows' own
//! picture decoders show at most the first frame. libwebp's animation
//! decoder gives the interface each frame in turn, already composed (a frame
//! may only redraw part of the picture) and scaled to the size it is drawn
//! at, so a playing sticker holds one canvas and one frame, never all its
//! frames.

use std::mem::MaybeUninit;

use libwebp_sys as webp;

/// Chromium's rule, which WhatsApp Web's browser follows: a frame that asks
/// for 10 ms or less is shown for 100 ms (such files mean "as fast as the
/// old players went", not 100 frames a second).
const SHORTEST_FRAME_MS: i32 = 10;
const SHORT_FRAME_MS: i32 = 100;

/// Whether the bytes are an animated WebP: an extended ("VP8X") header with
/// its animation flag.
pub fn is_animated(bytes: &[u8]) -> bool {
    bytes.len() >= 21
        && &bytes[0..4] == b"RIFF"
        && &bytes[8..12] == b"WEBP"
        && &bytes[12..16] == b"VP8X"
        && bytes[20] & 0x02 != 0
}

/// The widest or tallest canvas played: far past a sticker's 512 or a GIF's.
const MAX_SIDE: usize = 2048;

/// The canvas an extended WebP says it has (its VP8X chunk: width and
/// height less one, 24 bits each, after the flags and 3 reserved bytes).
fn canvas_size(bytes: &[u8]) -> Option<(usize, usize)> {
    let size = bytes.get(24..30)?;
    let width = usize::from(size[0]) | usize::from(size[1]) << 8 | usize::from(size[2]) << 16;
    let height = usize::from(size[3]) | usize::from(size[4]) << 8 | usize::from(size[5]) << 16;
    Some((width + 1, height + 1))
}

/// One animated sticker being played.
pub struct Anim {
    /// The file, which libwebp reads from while it decodes.
    _data: Vec<u8>,
    decoder: *mut webp::WebPAnimDecoder,
    canvas: (usize, usize),
    size: (usize, usize),
    /// When the last frame given ended, in milliseconds from the start.
    shown_until: i32,
    /// For each column (then row) of the frame, the canvas's it is made of.
    across: Vec<Vec<(usize, f32)>>,
    down: Vec<Vec<(usize, f32)>>,
    /// The canvas scaled across only, between the two passes.
    half: Vec<f32>,
}

impl Anim {
    /// Opens an animated WebP to be drawn no wider or taller than `side`
    /// pixels (never larger than it was made). None when it is not an
    /// animated WebP or libwebp cannot read it.
    pub fn open(data: Vec<u8>, side: u32) -> Option<Anim> {
        if !is_animated(&data) {
            return None;
        }
        // A canvas past any sticker's or GIF's: libwebp would set aside
        // room for it (gigabytes, for the largest a file can claim) before
        // anything else is read.
        let (width, height) = canvas_size(&data)?;
        if width > MAX_SIDE || height > MAX_SIDE {
            return None;
        }
        let mut options = MaybeUninit::<webp::WebPAnimDecoderOptions>::uninit();
        // SAFETY: libwebp fills in the options it is given room for.
        if unsafe { webp::WebPAnimDecoderOptionsInit(options.as_mut_ptr()) } == 0 {
            return None;
        }
        // SAFETY: initialised by the call above.
        let mut options = unsafe { options.assume_init() };
        // Premultiplied BGRA: what WinUI's WriteableBitmap takes, and what
        // averages correctly when scaled down.
        options.color_mode = webp::MODE_bgrA;
        options.use_threads = 0;
        let bytes = webp::WebPData {
            bytes: data.as_ptr(),
            size: data.len(),
        };
        // SAFETY: `bytes` points into `data`, which `Anim` keeps for as long
        // as the decoder lives (it is dropped after the decoder, see Drop).
        let decoder = unsafe { webp::WebPAnimDecoderNew(&bytes, &options) };
        if decoder.is_null() {
            return None;
        }
        let mut info = MaybeUninit::<webp::WebPAnimInfo>::zeroed();
        // SAFETY: a live decoder, and room for its answer.
        let read = unsafe { webp::WebPAnimDecoderGetInfo(decoder, info.as_mut_ptr()) };
        // SAFETY: zeroed, then filled in when `read` is not 0.
        let info = unsafe { info.assume_init() };
        if read == 0
            || info.canvas_width == 0
            || info.canvas_height == 0
            || info.frame_count == 0
            || info.canvas_width as usize > MAX_SIDE
            || info.canvas_height as usize > MAX_SIDE
        {
            // SAFETY: made above and not used again.
            unsafe { webp::WebPAnimDecoderDelete(decoder) };
            return None;
        }
        let canvas = (info.canvas_width as usize, info.canvas_height as usize);
        let size = fit(canvas, side.max(1) as usize);
        Some(Anim {
            _data: data,
            decoder,
            canvas,
            size,
            shown_until: 0,
            across: taps(canvas.0, size.0),
            down: taps(canvas.1, size.1),
            half: vec![0.0; size.0 * canvas.1 * 4],
        })
    }

    /// The frames' width and height, in pixels.
    pub fn size(&self) -> (usize, usize) {
        self.size
    }

    /// Writes the next frame into `out` (width × height premultiplied BGRA
    /// pixels) and says how long it stays on screen, in milliseconds. None
    /// after the last frame, or when `out` is the wrong size.
    pub fn next(&mut self, out: &mut [u8]) -> Option<i32> {
        if out.len() != self.size.0 * self.size.1 * 4 {
            return None;
        }
        // SAFETY: a live decoder.
        if unsafe { webp::WebPAnimDecoderHasMoreFrames(self.decoder) } == 0 {
            return None;
        }
        let mut pixels: *mut u8 = std::ptr::null_mut();
        let mut ends_at = 0;
        // SAFETY: a live decoder; it points `pixels` at its own canvas.
        if unsafe { webp::WebPAnimDecoderGetNext(self.decoder, &mut pixels, &mut ends_at) } == 0
            || pixels.is_null()
        {
            return None;
        }
        // SAFETY: libwebp's canvas: width × height pixels of 4 bytes, valid
        // until the next call on the decoder.
        let canvas =
            unsafe { std::slice::from_raw_parts(pixels, self.canvas.0 * self.canvas.1 * 4) };
        self.shrink(canvas, out);
        let mut lasts = ends_at.saturating_sub(self.shown_until);
        self.shown_until = ends_at;
        if lasts <= SHORTEST_FRAME_MS {
            lasts = SHORT_FRAME_MS;
        }
        Some(lasts)
    }

    /// The canvas scaled to the frame's size: each of the frame's pixels the
    /// average of the canvas's under it (across, then down).
    fn shrink(&mut self, canvas: &[u8], out: &mut [u8]) {
        if self.canvas == self.size {
            out.copy_from_slice(canvas);
            return;
        }
        let (canvas_width, canvas_height) = self.canvas;
        let (width, _) = self.size;
        for y in 0..canvas_height {
            let row = &canvas[y * canvas_width * 4..(y + 1) * canvas_width * 4];
            for (x, taps) in self.across.iter().enumerate() {
                let mut sum = [0f32; 4];
                for &(from, weight) in taps {
                    for (channel, total) in sum.iter_mut().enumerate() {
                        *total += f32::from(row[from * 4 + channel]) * weight;
                    }
                }
                self.half[(y * width + x) * 4..(y * width + x) * 4 + 4].copy_from_slice(&sum);
            }
        }
        for (y, taps) in self.down.iter().enumerate() {
            for x in 0..width {
                let mut sum = [0f32; 4];
                for &(from, weight) in taps {
                    let at = (from * width + x) * 4;
                    for (channel, total) in sum.iter_mut().enumerate() {
                        *total += self.half[at + channel] * weight;
                    }
                }
                let at = (y * width + x) * 4;
                for (channel, total) in sum.iter().enumerate() {
                    out[at + channel] = (total + 0.5).clamp(0.0, 255.0) as u8;
                }
            }
        }
    }
}

impl Drop for Anim {
    fn drop(&mut self) {
        // SAFETY: made in `open`, deleted once; `_data` is dropped after.
        unsafe { webp::WebPAnimDecoderDelete(self.decoder) };
    }
}

/// The canvas's size fitted within `side` pixels, keeping its shape; never
/// larger than it is.
fn fit((width, height): (usize, usize), side: usize) -> (usize, usize) {
    let longest = width.max(height);
    if longest <= side {
        return (width, height);
    }
    let scale = side as f64 / longest as f64;
    (
        ((width as f64 * scale).round() as usize).max(1),
        ((height as f64 * scale).round() as usize).max(1),
    )
}

/// For each of `to` pixels, the `from` pixels it covers and how much of it
/// each makes (adding up to 1): an area average, for scaling down.
fn taps(from: usize, to: usize) -> Vec<Vec<(usize, f32)>> {
    let scale = from as f64 / to as f64;
    (0..to)
        .map(|index| {
            let start = index as f64 * scale;
            let end = (start + scale).min(from as f64);
            let mut taps = Vec::new();
            let mut pixel = start.floor() as usize;
            while (pixel as f64) < end && pixel < from {
                let covered = end.min(pixel as f64 + 1.0) - start.max(pixel as f64);
                if covered > 0.0 {
                    taps.push((pixel, (covered / scale) as f32));
                }
                pixel += 1;
            }
            taps
        })
        .collect()
}

/// Maximum sticker file size accepted for thumbnail generation (16 MiB).
const MAX_THUMB_INPUT: usize = 16 * 1024 * 1024;

/// Builds a small static WebP thumbnail (at most `max_side` pixels on its
/// longest edge) from a static or animated WebP sticker, whose first frame
/// that shows something it is (see `still_frame`). Returns `None` if the
/// input is invalid or exceeds safety bounds.
pub fn make_thumbnail(bytes: &[u8], max_side: u32) -> Option<Vec<u8>> {
    if bytes.is_empty() || bytes.len() > MAX_THUMB_INPUT {
        return None;
    }
    let max_side = max_side.max(1) as usize;
    let (rgba, width, height) = if is_animated(bytes) {
        let mut anim = Anim::open(bytes.to_vec(), max_side as u32)?;
        let (width, height) = anim.size();
        let bgra = still_frame(&mut anim)?;
        (premultiplied_bgra_to_rgba(&bgra), width, height)
    } else {
        let mut raw_width: i32 = 0;
        let mut raw_height: i32 = 0;
        // SAFETY: `bytes` is a valid slice; libwebp reads only its header.
        let ok = unsafe {
            webp::WebPGetInfo(bytes.as_ptr(), bytes.len(), &mut raw_width, &mut raw_height)
        };
        if ok == 0 || raw_width <= 0 || raw_height <= 0 {
            return None;
        }
        let (src_w, src_h) = (raw_width as usize, raw_height as usize);
        if src_w > MAX_SIDE || src_h > MAX_SIDE {
            return None;
        }
        // Already small and static: keep as-is without re-encoding.
        if src_w.max(src_h) <= max_side && bytes.len() <= 8 * 1024 {
            return Some(bytes.to_vec());
        }
        let (src, w, h) = decode_still(bytes)?;
        let (dst_w, dst_h) = fit((w, h), max_side);
        let scaled = if (dst_w, dst_h) == (w, h) {
            src
        } else {
            scale_rgba(&src, (w, h), (dst_w, dst_h))
        };
        (scaled, dst_w, dst_h)
    };
    encode_rgba_webp(&rgba, width, height, 75.0)
}

/// A still WebP's pixels, straight RGBA, with its width and height.
fn decode_still(bytes: &[u8]) -> Option<(Vec<u8>, usize, usize)> {
    let mut width: i32 = 0;
    let mut height: i32 = 0;
    // Before the pixels are made room for: a few bytes can say 16383 by 16383.
    // SAFETY: `bytes` is a valid slice, of which only the header is read.
    let known = unsafe { webp::WebPGetInfo(bytes.as_ptr(), bytes.len(), &mut width, &mut height) };
    if known == 0 || width as usize > MAX_SIDE || height as usize > MAX_SIDE {
        return None;
    }
    // SAFETY: `bytes` is a valid slice; libwebp allocates the decoded RGBA
    // buffer, which is copied and freed below with WebPFree.
    let decoded =
        unsafe { webp::WebPDecodeRGBA(bytes.as_ptr(), bytes.len(), &mut width, &mut height) };
    if decoded.is_null() {
        return None;
    }
    let (w, h) = (width.max(0) as usize, height.max(0) as usize);
    let pixels = (w > 0 && h > 0 && w <= MAX_SIDE && h <= MAX_SIDE).then(|| {
        // SAFETY: libwebp decoded `w * h * 4` RGBA bytes.
        unsafe { std::slice::from_raw_parts(decoded, w * h * 4) }.to_vec()
    });
    // SAFETY: allocated by WebPDecodeRGBA above, freed once.
    unsafe { webp::WebPFree(decoded.cast()) };
    Some((pixels?, w, h))
}

/// How many frames of an animation are gone through for one that shows
/// something, and how long after the first such frame it is taken (a fade
/// from black is still nearly black on its first).
const MAX_BLANK_FRAMES: usize = 120;
const FADED_IN_MS: i32 = 500;

/// The picture of an animation standing still (premultiplied BGRA): its first
/// frame, or for one that begins with nothing on it (a clip fading in from
/// black, whose tile would be a black square), what it shows once it has
/// faded in.
fn still_frame(anim: &mut Anim) -> Option<Vec<u8>> {
    let (width, height) = anim.size();
    let mut frame = vec![0u8; width * height * 4];
    anim.next(&mut frame)?;
    if !is_blank(&frame) {
        return Some(frame);
    }
    let mut later = vec![0u8; frame.len()];
    let mut shown = None;
    for _ in 0..MAX_BLANK_FRAMES {
        let Some(stays) = anim.next(&mut later) else {
            break;
        };
        if !is_blank(&later) {
            frame.copy_from_slice(&later);
            shown.get_or_insert(0);
        }
        if let Some(since) = shown.as_mut() {
            *since += stays;
            if *since >= FADED_IN_MS {
                break;
            }
        }
    }
    Some(frame)
}

/// Whether a frame (premultiplied BGRA) shows nothing: all but clear, or one
/// colour over more than half of it.
fn is_blank(frame: &[u8]) -> bool {
    let pixels = frame.as_chunks::<4>().0;
    let mut seen = 0u64;
    let mut sum = [0u64; 3];
    for pixel in pixels.iter().filter(|pixel| pixel[3] >= 32) {
        seen += 1;
        for (total, value) in sum.iter_mut().zip(pixel) {
            *total += u64::from(*value);
        }
    }
    let few = pixels.len() as u64 / 100;
    if seen <= few {
        return true;
    }
    if seen <= pixels.len() as u64 / 2 {
        return false;
    }
    let mean = sum.map(|total| (total / seen) as i32);
    let other = pixels
        .iter()
        .filter(|pixel| {
            pixel[3] >= 32
                && pixel
                    .iter()
                    .zip(mean)
                    .any(|(value, mean)| (i32::from(*value) - mean).abs() > 24)
        })
        .count() as u64;
    other <= few
}

/// How many cells a side a picture's look is taken in.
const LOOK_CELLS: usize = 16;

/// What a still WebP looks like, small enough to hold beside hundreds of
/// others: the mean colour of each of its cells (premultiplied RGBA), and
/// its shape.
#[derive(Debug, Clone, PartialEq)]
pub struct Look {
    cells: Vec<u8>,
    shape: (usize, usize),
}

/// The look of a still WebP (a sticker's small picture).
pub fn look(bytes: &[u8]) -> Option<Look> {
    if is_animated(bytes) {
        return None;
    }
    let (rgba, width, height) = decode_still(bytes)?;
    let mut cells = scale_rgba(&rgba, (width, height), (LOOK_CELLS, LOOK_CELLS));
    for cell in cells.as_chunks_mut::<4>().0 {
        let alpha = u16::from(cell[3]);
        for value in &mut cell[..3] {
            *value = (u16::from(*value) * alpha / 255) as u8;
        }
    }
    Some(Look {
        cells,
        shape: (width, height),
    })
}

impl Look {
    /// Whether two pictures are the same one: saved again by another app, so
    /// off by a shade here and there, but nowhere by more. Two of one
    /// template with other words on them are apart where the words are.
    pub fn same(&self, other: &Look) -> bool {
        const CELL: u8 = 12;
        const MEAN: u32 = 2;
        if self.shape != other.shape {
            return false;
        }
        let mut total = 0u32;
        for (a, b) in self.cells.iter().zip(&other.cells) {
            let apart = a.abs_diff(*b);
            if apart > CELL {
                return false;
            }
            total += u32::from(apart);
        }
        total <= MEAN * self.cells.len() as u32
    }

    /// Nothing to go by: one colour, or clear, all over.
    pub fn is_plain(&self) -> bool {
        let cells = self.cells.as_chunks::<4>().0;
        (0..4).all(|channel| {
            let values = || cells.iter().map(|cell| cell[channel]);
            let (low, high) = (values().min(), values().max());
            high.unwrap_or(0) - low.unwrap_or(0) <= 12
        })
    }
}

/// How many frames an animated WebP has, and how long it plays for, in
/// milliseconds; none and 0 for a still one. Read from its chunks alone.
pub fn length(bytes: &[u8]) -> (u32, u32) {
    let (mut frames, mut plays) = (0u32, 0u32);
    if !is_animated(bytes) {
        return (frames, plays);
    }
    let mut at = 12;
    while let Some(head) = bytes.get(at..at + 8) {
        let size = u32::from_le_bytes([head[4], head[5], head[6], head[7]]) as usize;
        // A frame's own chunk: its place and size, then how long it stays.
        if &head[..4] == b"ANMF"
            && let Some(stays) = bytes.get(at + 20..at + 23)
        {
            frames += 1;
            plays = plays.saturating_add(u32::from_le_bytes([stays[0], stays[1], stays[2], 0]));
        }
        at = at.saturating_add(8 + size + size % 2);
    }
    (frames, plays)
}

/// The longest an animated sticker plays: WhatsApp's limit, ten seconds.
const MAX_STICKER_MS: i32 = 10_000;
/// A picture from the web refused past this before decoding.
const MAX_WEB_INPUT: usize = 24 * 1024 * 1024;

/// The ways an animation is fitted into a sticker, tried in turn: its
/// quality, the shortest time kept between two frames (the others dropped),
/// how long it plays, how much of the square it fills (in percent), and
/// about how big it comes out against the first way. A full-frame clip can
/// be many times WhatsApp's limit, and each try encodes it all again, so
/// after a try the next one taken is the first expected to fit.
const ANIMATION_FITS: [(f32, i32, i32, usize, f32); 11] = [
    (75.0, 30, MAX_STICKER_MS, 100, 1.0),
    (60.0, 30, MAX_STICKER_MS, 100, 0.8),
    (45.0, 50, MAX_STICKER_MS, 100, 0.6),
    (45.0, 100, MAX_STICKER_MS, 100, 0.4),
    (30.0, 100, MAX_STICKER_MS, 100, 0.32),
    (30.0, 150, MAX_STICKER_MS, 100, 0.24),
    (20.0, 200, MAX_STICKER_MS, 100, 0.16),
    (20.0, 200, 6_000, 100, 0.1),
    (15.0, 250, 4_000, 100, 0.06),
    (15.0, 250, 4_000, 75, 0.035),
    (10.0, 300, 3_000, 60, 0.02),
];

/// A picture from the web (GIPHY's GIFs and stickers) made a WhatsApp sticker.
#[derive(Debug)]
pub enum WebSticker {
    /// Animated: encoded already, `side`×`side`, under the size asked for.
    Animated(Vec<u8>),
    /// Still: `side`×`side` straight RGBA, for the still sticker's encoder.
    Still(Vec<u8>),
}

/// A WebP from the web as a sticker: centred on a transparent square of
/// `side` pixels (made smaller to fit, never larger). An animated one keeps
/// its first ten seconds, its quality, then its frame rate, length and size
/// lowered until it is no bigger than `max_bytes` (see ANIMATION_FITS). None
/// when it isn't a WebP libwebp can read, or can't be made small enough.
pub fn web_sticker(bytes: &[u8], side: usize, max_bytes: usize) -> Option<WebSticker> {
    if bytes.is_empty() || bytes.len() > MAX_WEB_INPUT || side == 0 {
        return None;
    }
    if is_animated(bytes) {
        let mut at = 0;
        loop {
            let (quality, gap, length, fills, expected) = ANIMATION_FITS[at];
            let encoded = encode_animation(bytes, side, side * fills / 100, quality, gap, length)?;
            if encoded.len() <= max_bytes {
                return Some(WebSticker::Animated(encoded));
            }
            // How big the first way would have come out, judged by this one:
            // the next way expected to come in under the limit, with room.
            let first = encoded.len() as f32 / expected;
            let room = max_bytes as f32 * 0.9;
            at = match ANIMATION_FITS[at + 1..]
                .iter()
                .position(|&(.., expected)| first * expected <= room)
            {
                Some(skipped) => at + 1 + skipped,
                None if at + 1 < ANIMATION_FITS.len() => ANIMATION_FITS.len() - 1,
                None => return None,
            };
        }
    }
    let mut width: i32 = 0;
    let mut height: i32 = 0;
    // SAFETY: `bytes` is a valid slice; libwebp reads only its header.
    if unsafe { webp::WebPGetInfo(bytes.as_ptr(), bytes.len(), &mut width, &mut height) } == 0
        || width <= 0
        || height <= 0
        || width as usize > MAX_SIDE
        || height as usize > MAX_SIDE
    {
        return None;
    }
    // SAFETY: a valid WebP slice; libwebp allocates the pixels, freed below.
    let decoded =
        unsafe { webp::WebPDecodeRGBA(bytes.as_ptr(), bytes.len(), &mut width, &mut height) };
    if decoded.is_null() {
        return None;
    }
    if width <= 0 || height <= 0 || width as usize > MAX_SIDE || height as usize > MAX_SIDE {
        // SAFETY: allocated by WebPDecodeRGBA above, freed once.
        unsafe { webp::WebPFree(decoded.cast()) };
        return None;
    }
    let (w, h) = (width as usize, height as usize);
    // SAFETY: libwebp decoded `w * h * 4` RGBA bytes.
    let source = unsafe { std::slice::from_raw_parts(decoded, w * h * 4) };
    let size = fit((w, h), side);
    let picture = if size == (w, h) {
        source.to_vec()
    } else {
        scale_rgba(source, (w, h), size)
    };
    // SAFETY: allocated by WebPDecodeRGBA above, freed once.
    unsafe { webp::WebPFree(decoded.cast()) };
    let mut canvas = vec![0u8; side * side * 4];
    centre(&picture, size, &mut canvas, side);
    Some(WebSticker::Still(canvas))
}

/// `picture` (straight RGBA, `width`×`height`) in the middle of `canvas`
/// (`side`×`side`).
fn centre(picture: &[u8], (width, height): (usize, usize), canvas: &mut [u8], side: usize) {
    let (left, top) = ((side - width) / 2, (side - height) / 2);
    for y in 0..height {
        let to = ((top + y) * side + left) * 4;
        canvas[to..to + width * 4].copy_from_slice(&picture[y * width * 4..(y + 1) * width * 4]);
    }
}

/// An animated WebP's frames, fitted within `fills` pixels and centred on a
/// transparent `side`×`side` canvas, encoded at `quality`: those of its first
/// `length` milliseconds, each at least `gap` after the last one kept (the
/// one kept stays on screen in place of those dropped).
fn encode_animation(
    bytes: &[u8],
    side: usize,
    fills: usize,
    quality: f32,
    gap: i32,
    length: i32,
) -> Option<Vec<u8>> {
    let mut anim = Anim::open(bytes.to_vec(), fills.clamp(1, side) as u32)?;
    let size = anim.size();
    let mut frame = vec![0u8; size.0 * size.1 * 4];
    let mut canvas = vec![0u8; side * side * 4];
    let mut options = MaybeUninit::<webp::WebPAnimEncoderOptions>::uninit();
    // SAFETY: libwebp fills in the options it is given room for.
    if unsafe { webp::WebPAnimEncoderOptionsInit(options.as_mut_ptr()) } == 0 {
        return None;
    }
    // SAFETY: initialised by the call above.
    let options = unsafe { options.assume_init() };
    let mut config = MaybeUninit::<webp::WebPConfig>::uninit();
    // SAFETY: as above.
    if unsafe { webp::WebPConfigInit(config.as_mut_ptr()) } == 0 {
        return None;
    }
    // SAFETY: initialised by the call above.
    let mut config = unsafe { config.assume_init() };
    config.lossless = 0;
    config.quality = quality;
    config.method = 4;
    // SAFETY: valid options; the encoder is deleted before returning.
    let encoder = unsafe { webp::WebPAnimEncoderNew(side as i32, side as i32, &options) };
    if encoder.is_null() {
        return None;
    }
    let mut at = 0;
    let mut kept: Option<i32> = None;
    let mut added = true;
    while at < length {
        let Some(lasts) = anim.next(&mut frame) else {
            break;
        };
        if kept.is_none_or(|kept| at - kept >= gap) {
            kept = Some(at);
            centre(&premultiplied_bgra_to_rgba(&frame), size, &mut canvas, side);
            let mut picture = MaybeUninit::<webp::WebPPicture>::uninit();
            // SAFETY: libwebp fills in the picture; it is freed after use.
            added = unsafe { webp::WebPPictureInit(picture.as_mut_ptr()) } != 0;
            if !added {
                break;
            }
            // SAFETY: initialised by the call above.
            let mut picture = unsafe { picture.assume_init() };
            picture.width = side as i32;
            picture.height = side as i32;
            picture.use_argb = 1;
            // SAFETY: `canvas` holds side×side pixels of 4 bytes, the stride
            // given; the encoder copies what it needs before returning.
            added = unsafe {
                webp::WebPPictureImportRGBA(&mut picture, canvas.as_ptr(), (side * 4) as i32) != 0
                    && webp::WebPAnimEncoderAdd(encoder, &mut picture, at, &config) != 0
            };
            // SAFETY: imported above, freed once.
            unsafe { webp::WebPPictureFree(&mut picture) };
            if !added {
                break;
            }
        }
        at = at.saturating_add(lasts).min(length);
    }
    let mut result = None;
    // SAFETY: the encoder is live; the null picture ends the animation at
    // `at`; libwebp owns `data` until it is cleared.
    unsafe {
        if added
            && kept.is_some()
            && webp::WebPAnimEncoderAdd(encoder, std::ptr::null_mut(), at, &config) != 0
        {
            let mut data = MaybeUninit::<webp::WebPData>::zeroed().assume_init();
            if webp::WebPAnimEncoderAssemble(encoder, &mut data) != 0 && !data.bytes.is_null() {
                result = Some(std::slice::from_raw_parts(data.bytes, data.size).to_vec());
            }
            webp::WebPDataClear(&mut data);
        }
        webp::WebPAnimEncoderDelete(encoder);
    }
    result
}

/// Converts premultiplied BGRA (from `Anim`) into straight RGBA for `WebPEncodeRGBA`.
fn premultiplied_bgra_to_rgba(bgra: &[u8]) -> Vec<u8> {
    let mut rgba = vec![0u8; bgra.len()];
    for (src, dst) in bgra
        .as_chunks::<4>()
        .0
        .iter()
        .zip(rgba.as_chunks_mut::<4>().0.iter_mut())
    {
        let a = src[3];
        if a == 0 {
            *dst = [0, 0, 0, 0];
        } else if a == 255 {
            *dst = [src[2], src[1], src[0], 255];
        } else {
            let af = f32::from(a);
            *dst = [
                ((f32::from(src[2]) * 255.0 / af) + 0.5).clamp(0.0, 255.0) as u8,
                ((f32::from(src[1]) * 255.0 / af) + 0.5).clamp(0.0, 255.0) as u8,
                ((f32::from(src[0]) * 255.0 / af) + 0.5).clamp(0.0, 255.0) as u8,
                a,
            ];
        }
    }
    rgba
}

/// Area-averages straight RGBA in premultiplied space so transparent edges
/// don't pick up dark fringes when scaled down.
fn scale_rgba(
    src: &[u8],
    (src_w, src_h): (usize, usize),
    (dst_w, dst_h): (usize, usize),
) -> Vec<u8> {
    let across = taps(src_w, dst_w);
    let down = taps(src_h, dst_h);
    let mut half = vec![0.0f32; dst_w * src_h * 4];
    for y in 0..src_h {
        let row = &src[y * src_w * 4..(y + 1) * src_w * 4];
        for (x, x_taps) in across.iter().enumerate() {
            let mut sum = [0.0f32; 4];
            for &(from, weight) in x_taps {
                let p = &row[from * 4..from * 4 + 4];
                let a = f32::from(p[3]) / 255.0;
                sum[0] += f32::from(p[0]) * a * weight;
                sum[1] += f32::from(p[1]) * a * weight;
                sum[2] += f32::from(p[2]) * a * weight;
                sum[3] += f32::from(p[3]) * weight;
            }
            half[(y * dst_w + x) * 4..(y * dst_w + x) * 4 + 4].copy_from_slice(&sum);
        }
    }
    let mut out = vec![0u8; dst_w * dst_h * 4];
    for (y, y_taps) in down.iter().enumerate() {
        for x in 0..dst_w {
            let mut sum = [0.0f32; 4];
            for &(from, weight) in y_taps {
                let at = (from * dst_w + x) * 4;
                for (channel, total) in sum.iter_mut().enumerate() {
                    *total += half[at + channel] * weight;
                }
            }
            let at = (y * dst_w + x) * 4;
            let a = (sum[3] + 0.5).clamp(0.0, 255.0) as u8;
            if a == 0 {
                out[at..at + 4].copy_from_slice(&[0, 0, 0, 0]);
            } else {
                let inv = 255.0 / sum[3].max(1.0);
                out[at] = (sum[0] * inv + 0.5).clamp(0.0, 255.0) as u8;
                out[at + 1] = (sum[1] * inv + 0.5).clamp(0.0, 255.0) as u8;
                out[at + 2] = (sum[2] * inv + 0.5).clamp(0.0, 255.0) as u8;
                out[at + 3] = a;
            }
        }
    }
    out
}

fn encode_rgba_webp(rgba: &[u8], width: usize, height: usize, quality: f32) -> Option<Vec<u8>> {
    if rgba.len() != width * height * 4 {
        return None;
    }
    let mut output: *mut u8 = std::ptr::null_mut();
    // SAFETY: `rgba` holds `width * height * 4` bytes; libwebp allocates `output`,
    // freed below with `WebPFree`.
    let size = unsafe {
        webp::WebPEncodeRGBA(
            rgba.as_ptr(),
            width as i32,
            height as i32,
            (width * 4) as i32,
            quality,
            &mut output,
        )
    };
    if size == 0 || output.is_null() {
        return None;
    }
    // SAFETY: libwebp wrote `size` bytes at `output`.
    let result = unsafe { std::slice::from_raw_parts(output, size) }.to_vec();
    // SAFETY: allocated by libwebp above, freed once.
    unsafe { webp::WebPFree(output.cast()) };
    Some(result)
}

/// Magic header for WinZap's temporary RGBA frame-sequence files (`WZSF`).
const CUSTOM_STICKER_MAGIC: &[u8; 4] = b"WZSF";
/// Maximum frames accepted in a custom animated sticker input.
const MAX_CUSTOM_FRAMES: usize = 300;
/// Maximum input bytes for a custom frame-sequence file (256 MiB).
const MAX_CUSTOM_INPUT: usize = 256 * 1024 * 1024;

/// Encodes a custom sticker from a `WZSF` binary RGBA frame sequence prepared
/// by the UI (`magic: "WZSF"`, `u32 width`, `u32 height`, `u32 frame_count`,
/// followed by `frame_count` records of `u32 duration_ms` + `width*height*4`
/// straight RGBA bytes). Single-frame inputs yield `WebSticker::Still`;
/// multi-frame inputs use the same adaptive `ANIMATION_FITS` ladder as web
/// stickers so the resulting animated WebP fits within `max_bytes` (500 KB)
/// and `MAX_STICKER_MS` (10 s).
pub fn encode_custom_sticker(bytes: &[u8], side: usize, max_bytes: usize) -> Option<WebSticker> {
    if side == 0 || bytes.len() < 16 || bytes.len() > MAX_CUSTOM_INPUT {
        return None;
    }
    if &bytes[0..4] != CUSTOM_STICKER_MAGIC {
        return None;
    }
    let width = u32::from_le_bytes(bytes[4..8].try_into().ok()?) as usize;
    let height = u32::from_le_bytes(bytes[8..12].try_into().ok()?) as usize;
    let count = u32::from_le_bytes(bytes[12..16].try_into().ok()?) as usize;
    if width == 0
        || height == 0
        || width > MAX_SIDE
        || height > MAX_SIDE
        || count == 0
        || count > MAX_CUSTOM_FRAMES
    {
        return None;
    }
    let frame_bytes = width.checked_mul(height)?.checked_mul(4)?;
    let record_bytes = frame_bytes.checked_add(4)?;
    let expected = 16usize.checked_add(record_bytes.checked_mul(count)?)?;
    if bytes.len() != expected {
        return None;
    }

    let mut frames: Vec<(&[u8], i32)> = Vec::with_capacity(count);
    let mut cursor = 16;
    for _ in 0..count {
        let dur =
            u32::from_le_bytes(bytes[cursor..cursor + 4].try_into().ok()?).clamp(20, 2_000) as i32;
        cursor += 4;
        frames.push((&bytes[cursor..cursor + frame_bytes], dur));
        cursor += frame_bytes;
    }

    if frames.len() == 1 {
        let size = fit((width, height), side);
        let picture = if size == (width, height) {
            frames[0].0.to_vec()
        } else {
            scale_rgba(frames[0].0, (width, height), size)
        };
        let mut canvas = vec![0u8; side * side * 4];
        centre(&picture, size, &mut canvas, side);
        return Some(WebSticker::Still(canvas));
    }

    let mut at = 0;
    loop {
        let (quality, gap, length, fills, expected_ratio) = ANIMATION_FITS[at];
        let encoded = encode_rgba_animation(
            &frames,
            (width, height),
            side,
            (side * fills / 100).max(1),
            quality,
            gap,
            length,
        )?;
        if encoded.len() <= max_bytes {
            return Some(WebSticker::Animated(encoded));
        }
        let first = encoded.len() as f32 / expected_ratio;
        let room = max_bytes as f32 * 0.9;
        at = match ANIMATION_FITS[at + 1..]
            .iter()
            .position(|&(.., ratio)| first * ratio <= room)
        {
            Some(skipped) => at + 1 + skipped,
            None if at + 1 < ANIMATION_FITS.len() => ANIMATION_FITS.len() - 1,
            None => return None,
        };
    }
}

/// Encodes straight RGBA frames into a `side`×`side` animated WebP fitted
/// inside `fills` pixels, keeping frames within `length` ms spaced by at least
/// `gap` ms.
fn encode_rgba_animation(
    frames: &[(&[u8], i32)],
    src_size: (usize, usize),
    side: usize,
    fills: usize,
    quality: f32,
    gap: i32,
    length: i32,
) -> Option<Vec<u8>> {
    let target_size = fit(src_size, fills.clamp(1, side));
    let mut canvas = vec![0u8; side * side * 4];
    let mut options = MaybeUninit::<webp::WebPAnimEncoderOptions>::uninit();
    // SAFETY: libwebp fills in the options struct.
    if unsafe { webp::WebPAnimEncoderOptionsInit(options.as_mut_ptr()) } == 0 {
        return None;
    }
    // SAFETY: initialised above.
    let options = unsafe { options.assume_init() };
    let mut config = MaybeUninit::<webp::WebPConfig>::uninit();
    // SAFETY: libwebp fills in the config struct.
    if unsafe { webp::WebPConfigInit(config.as_mut_ptr()) } == 0 {
        return None;
    }
    // SAFETY: initialised above.
    let mut config = unsafe { config.assume_init() };
    config.lossless = 0;
    config.quality = quality;
    config.method = 4;
    // SAFETY: valid options; encoder deleted before returning.
    let encoder = unsafe { webp::WebPAnimEncoderNew(side as i32, side as i32, &options) };
    if encoder.is_null() {
        return None;
    }
    let mut at = 0i32;
    let mut kept: Option<i32> = None;
    let mut kept_count = 0usize;
    let mut added = true;
    for (idx, &(rgba, lasts)) in frames.iter().enumerate() {
        if at >= length {
            break;
        }
        let is_last = idx + 1 == frames.len();
        if kept.is_none_or(|prev| at - prev >= gap) || (is_last && kept_count == 1 && at > 0) {
            kept = Some(at);
            kept_count += 1;
            canvas.fill(0);
            if target_size == src_size {
                centre(rgba, target_size, &mut canvas, side);
            } else {
                let scaled = scale_rgba(rgba, src_size, target_size);
                centre(&scaled, target_size, &mut canvas, side);
            }
            let mut picture = MaybeUninit::<webp::WebPPicture>::uninit();
            // SAFETY: libwebp initialises picture; freed after use.
            added = unsafe { webp::WebPPictureInit(picture.as_mut_ptr()) } != 0;
            if !added {
                break;
            }
            // SAFETY: initialised above.
            let mut picture = unsafe { picture.assume_init() };
            picture.width = side as i32;
            picture.height = side as i32;
            picture.use_argb = 1;
            // SAFETY: `canvas` holds `side * side * 4` RGBA bytes.
            added = unsafe {
                webp::WebPPictureImportRGBA(&mut picture, canvas.as_ptr(), (side * 4) as i32) != 0
                    && webp::WebPAnimEncoderAdd(encoder, &mut picture, at, &config) != 0
            };
            // SAFETY: imported above, freed once.
            unsafe { webp::WebPPictureFree(&mut picture) };
            if !added {
                break;
            }
        }
        at = at.saturating_add(lasts).min(length);
    }
    let mut result = None;
    // SAFETY: encoder is live; null picture flushes the animation at `at`.
    unsafe {
        if added
            && kept.is_some()
            && webp::WebPAnimEncoderAdd(encoder, std::ptr::null_mut(), at, &config) != 0
        {
            let mut data = MaybeUninit::<webp::WebPData>::zeroed().assume_init();
            if webp::WebPAnimEncoderAssemble(encoder, &mut data) != 0 && !data.bytes.is_null() {
                result = Some(std::slice::from_raw_parts(data.bytes, data.size).to_vec());
            }
            webp::WebPDataClear(&mut data);
        }
        webp::WebPAnimEncoderDelete(encoder);
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A two-frame animated WebP, made with libwebp's own animation encoder.
    fn animation(width: i32, height: i32, colours: &[[u8; 4]], frame_ms: i32) -> Vec<u8> {
        let frames: Vec<Vec<u8>> = colours
            .iter()
            .map(|colour| colour.repeat((width * height) as usize))
            .collect();
        animation_of(width, height, &frames, frame_ms)
    }

    /// An animation of the frames given (straight RGBA, `width`×`height`).
    fn animation_of(width: i32, height: i32, frames: &[Vec<u8>], frame_ms: i32) -> Vec<u8> {
        let mut options = MaybeUninit::<webp::WebPAnimEncoderOptions>::uninit();
        // SAFETY: libwebp fills in the options; the encoder is deleted below.
        unsafe {
            assert_ne!(webp::WebPAnimEncoderOptionsInit(options.as_mut_ptr()), 0);
            let options = options.assume_init();
            let encoder = webp::WebPAnimEncoderNew(width, height, &options);
            assert!(!encoder.is_null());
            let mut config = MaybeUninit::<webp::WebPConfig>::uninit();
            assert_ne!(webp::WebPConfigInit(config.as_mut_ptr()), 0);
            let mut config = config.assume_init();
            config.lossless = 1;
            let mut at = 0;
            for rgba in frames {
                let mut picture = MaybeUninit::<webp::WebPPicture>::uninit();
                assert_ne!(webp::WebPPictureInit(picture.as_mut_ptr()), 0);
                let mut picture = picture.assume_init();
                picture.width = width;
                picture.height = height;
                picture.use_argb = 1;
                assert_ne!(
                    webp::WebPPictureImportRGBA(&mut picture, rgba.as_ptr(), width * 4),
                    0
                );
                assert_ne!(
                    webp::WebPAnimEncoderAdd(encoder, &mut picture, at, &config),
                    0
                );
                webp::WebPPictureFree(&mut picture);
                at += frame_ms;
            }
            assert_ne!(
                webp::WebPAnimEncoderAdd(encoder, std::ptr::null_mut(), at, &config),
                0
            );
            let mut data = MaybeUninit::<webp::WebPData>::zeroed().assume_init();
            assert_ne!(webp::WebPAnimEncoderAssemble(encoder, &mut data), 0);
            let bytes = std::slice::from_raw_parts(data.bytes, data.size).to_vec();
            webp::WebPDataClear(&mut data);
            webp::WebPAnimEncoderDelete(encoder);
            bytes
        }
    }

    #[test]
    fn a_clip_too_big_for_a_sticker_is_made_to_fit() {
        // Noise, which barely compresses: GIPHY's full-frame GIFs at their
        // worst. Far over the limit at first, it comes in under it.
        let mut seed = 0x2545_f491_u32;
        let frames: Vec<Vec<u8>> = (0..40)
            .map(|_| {
                (0..160 * 90)
                    .flat_map(|_| {
                        seed ^= seed << 13;
                        seed ^= seed >> 17;
                        seed ^= seed << 5;
                        let [r, g, b, _] = seed.to_le_bytes();
                        [r, g, b, 255]
                    })
                    .collect()
            })
            .collect();
        let clip = animation_of(160, 90, &frames, 40);
        let limit = 30 * 1024;
        let Some(WebSticker::Animated(sticker)) = web_sticker(&clip, 512, limit) else {
            panic!("not made to fit");
        };
        assert!(sticker.len() <= limit, "{} bytes", sticker.len());
        assert_eq!(canvas_size(&sticker), Some((512, 512)));
        assert!(Anim::open(sticker, 512).is_some());
    }

    #[test]
    fn a_web_sticker_is_centred_on_a_square() {
        // Animated, 40×20: a 512 square, animated still, under the size.
        let moving = animation(40, 20, &[[255, 0, 0, 255], [0, 0, 255, 255]], 100);
        let Some(WebSticker::Animated(sticker)) = web_sticker(&moving, 512, 500 * 1024) else {
            panic!("not made an animated sticker");
        };
        assert!(is_animated(&sticker));
        assert_eq!(canvas_size(&sticker), Some((512, 512)));
        let mut played = Anim::open(sticker, 512).unwrap();
        let mut frame = vec![0u8; 512 * 512 * 4];
        assert_eq!(played.next(&mut frame), Some(100));
        // Transparent around it, red (premultiplied BGRA) in the middle.
        assert_eq!(frame[3], 0);
        let middle = (256 * 512 + 256) * 4;
        assert!(frame[middle + 2] > 200 && frame[middle + 3] > 200);
        // Still, 100×50: shrunk to fit 64 and centred.
        let still = encode_rgba_webp(&[0, 255, 0, 255].repeat(100 * 50), 100, 50, 90.0).unwrap();
        let Some(WebSticker::Still(canvas)) = web_sticker(&still, 64, 0) else {
            panic!("not made a still sticker");
        };
        assert_eq!(canvas.len(), 64 * 64 * 4);
        assert_eq!(canvas[3], 0, "the corner stays clear");
        assert!(canvas[(32 * 64 + 32) * 4 + 1] > 200, "green in the middle");
        // Nothing to make one from.
        assert!(web_sticker(b"not a picture", 512, 500 * 1024).is_none());
    }

    #[test]
    fn a_canvas_too_big_to_play_is_refused_before_decoding() {
        let mut header = Vec::new();
        header.extend_from_slice(b"RIFF\0\0\0\0WEBPVP8X");
        header.extend_from_slice(&[10, 0, 0, 0, 0x02, 0, 0, 0]);
        // 16384 × 16384 (stored less one).
        header.extend_from_slice(&[0xFF, 0x3F, 0x00, 0xFF, 0x3F, 0x00]);
        assert!(is_animated(&header));
        assert_eq!(canvas_size(&header), Some((16384, 16384)));
        assert!(Anim::open(header, 160).is_none());
        assert_eq!(canvas_size(b"RIFF"), None);
    }

    #[test]
    fn plays_each_frame_once_scaled_with_its_time() {
        let file = animation(64, 32, &[[255, 0, 0, 255], [0, 0, 255, 128]], 80);
        assert!(is_animated(&file));
        let mut anim = Anim::open(file, 16).expect("opens");
        assert_eq!(anim.size(), (16, 8));
        let mut frame = vec![0u8; 16 * 8 * 4];
        assert_eq!(anim.next(&mut frame), Some(80));
        // Red, opaque, as BGRA.
        assert_eq!(&frame[0..4], &[0, 0, 255, 255]);
        assert_eq!(anim.next(&mut frame), Some(80));
        // Blue at half alpha, premultiplied.
        let pixel = &frame[40..44];
        assert!(
            (126..=130).contains(&pixel[0]) && pixel[1] == 0 && pixel[2] == 0,
            "{pixel:?}"
        );
        assert!((126..=130).contains(&pixel[3]), "{pixel:?}");
        assert_eq!(anim.next(&mut frame), None);
    }

    #[test]
    fn keeps_a_small_canvas_its_size_and_slows_instant_frames() {
        let file = animation(10, 10, &[[1, 2, 3, 255], [4, 5, 6, 255]], 5);
        let mut anim = Anim::open(file, 300).expect("opens");
        assert_eq!(anim.size(), (10, 10));
        let mut frame = vec![0u8; 10 * 10 * 4];
        assert_eq!(anim.next(&mut frame), Some(SHORT_FRAME_MS));
        assert_eq!(anim.next(&mut frame), Some(SHORT_FRAME_MS));
        assert_eq!(anim.next(&mut [0u8; 3]), None);
    }

    #[test]
    fn a_still_webp_is_not_played() {
        assert!(!is_animated(b"RIFF\0\0\0\0WEBPVP8 \0\0\0\0\0"));
        assert!(Anim::open(b"RIFF\0\0\0\0WEBPVP8X\0\0\0\0\x02\0\0\0".to_vec(), 100).is_none());
    }

    #[test]
    fn area_weights_add_up_to_one() {
        for (from, to) in [(512, 315), (512, 512), (7, 3), (100, 1)] {
            for taps in taps(from, to) {
                let total: f32 = taps.iter().map(|(_, weight)| weight).sum();
                assert!((total - 1.0).abs() < 1e-4, "{from}->{to}: {total}");
            }
        }
    }

    #[test]
    fn make_thumbnail_turns_animated_webp_into_small_static_webp() {
        let file = animation(512, 256, &[[200, 40, 20, 255], [20, 40, 200, 255]], 80);
        assert!(is_animated(&file));
        let thumb = make_thumbnail(&file, 160).expect("animated thumb");
        assert!(!is_animated(&thumb), "thumbnail must be static");
        let (mut w, mut h) = (0, 0);
        // SAFETY: `thumb` is a valid WebP slice returned by `make_thumbnail`.
        let ok = unsafe { webp::WebPGetInfo(thumb.as_ptr(), thumb.len(), &mut w, &mut h) };
        assert_ne!(ok, 0);
        assert_eq!((w, h), (160, 80));
    }

    /// A frame of one colour with a white square in its middle.
    fn with_square(colour: [u8; 4], width: usize, height: usize) -> Vec<u8> {
        let mut rgba = colour.repeat(width * height);
        for y in height / 4..height * 3 / 4 {
            for x in width / 4..width * 3 / 4 {
                rgba[(y * width + x) * 4..][..4].copy_from_slice(&[255; 4]);
            }
        }
        rgba
    }

    /// The middle and a corner of a thumbnail.
    fn middle_and_corner(thumb: &[u8]) -> ([u8; 4], [u8; 4]) {
        let (rgba, w, h) = decode_still(thumb).expect("a still picture");
        let at = |x: usize, y: usize| {
            let start = (y * w + x) * 4;
            [
                rgba[start],
                rgba[start + 1],
                rgba[start + 2],
                rgba[start + 3],
            ]
        };
        (at(w / 2, h / 2), at(2, 2))
    }

    #[test]
    fn a_clip_that_begins_black_is_shown_by_a_frame_with_something_on_it() {
        let black = [0u8, 0, 0, 255].repeat(128 * 128);
        let clear = [0u8, 0, 0, 0].repeat(128 * 128);
        let square = with_square([0, 0, 0, 255], 128, 128);
        for first in [&black, &clear] {
            let file = animation_of(
                128,
                128,
                &[first.clone(), first.clone(), square.clone()],
                80,
            );
            let (middle, _) = middle_and_corner(&make_thumbnail(&file, 160).unwrap());
            assert!(middle[0] > 200, "{middle:?}");
        }
        // Fading in: not the first frame that is a shade past black.
        let dim: Vec<Vec<u8>> = [0u8, 0, 40, 90, 140, 200, 255, 255, 255, 255]
            .iter()
            .map(|light| {
                square
                    .as_chunks::<4>()
                    .0
                    .iter()
                    .flat_map(|pixel| {
                        let shade = (u16::from(pixel[0]) * u16::from(*light) / 255) as u8;
                        [shade, shade, shade, 255]
                    })
                    .collect()
            })
            .collect();
        let file = animation_of(128, 128, &dim, 100);
        let (middle, _) = middle_and_corner(&make_thumbnail(&file, 160).unwrap());
        assert!(middle[0] > 200, "{middle:?}");
        // Never anything but black: black it is.
        let file = animation(128, 128, &[[0, 0, 0, 255], [2, 2, 2, 255]], 80);
        let (middle, _) = middle_and_corner(&make_thumbnail(&file, 160).unwrap());
        assert!(middle[0] < 10, "{middle:?}");
    }

    #[test]
    fn a_first_frame_with_little_on_it_is_still_the_one_shown() {
        // Words alone, in one colour, on nothing.
        let mut words = vec![0u8; 128 * 128 * 4];
        for y in 50..70 {
            for x in 20..100 {
                words[(y * 128 + x) * 4 + 3] = 255;
            }
        }
        let next = with_square([200, 0, 0, 255], 128, 128);
        let file = animation_of(128, 128, &[words, next], 80);
        let (middle, corner) = middle_and_corner(&make_thumbnail(&file, 160).unwrap());
        assert_eq!(corner[3], 0, "{corner:?}");
        assert!(middle[0] < 30 && middle[3] > 200, "{middle:?}");
    }

    #[test]
    fn the_same_picture_saved_again_looks_the_same() {
        let drawn = with_square([180, 60, 20, 255], 256, 256);
        let one = encode_rgba_webp(&drawn, 256, 256, 90.0).unwrap();
        let again = encode_rgba_webp(&drawn, 256, 256, 40.0).unwrap();
        assert_ne!(one, again);
        let looks: Vec<Look> = [&one, &again]
            .iter()
            .map(|file| look(&make_thumbnail(file, 160).unwrap()).unwrap())
            .collect();
        assert!(looks[0].same(&looks[1]));
        assert!(!looks[0].is_plain());
        // A small thing added is another picture.
        let mut other = drawn.clone();
        for y in 8..28 {
            for x in 8..40 {
                other[(y * 256 + x) * 4..][..4].copy_from_slice(&[20, 20, 255, 255]);
            }
        }
        let other = encode_rgba_webp(&other, 256, 256, 90.0).unwrap();
        let other = look(&make_thumbnail(&other, 160).unwrap()).unwrap();
        assert!(!looks[0].same(&other));
        // So is one of another shape.
        let wide = encode_rgba_webp(&[180u8, 60, 20, 255].repeat(256 * 128), 256, 128, 90.0);
        let wide = look(&wide.unwrap()).unwrap();
        assert!(!looks[0].same(&wide));
        assert!(wide.is_plain());
    }

    #[test]
    fn length_counts_an_animations_frames_and_time() {
        let file = animation(
            64,
            64,
            &[[200, 0, 0, 255], [0, 200, 0, 255], [0, 0, 200, 255]],
            70,
        );
        let (frames, plays) = length(&file);
        assert_eq!(frames, 3);
        assert!(plays >= 140, "{plays}");
        let still = encode_rgba_webp(&[9u8, 9, 9, 255].repeat(64 * 64), 64, 64, 80.0).unwrap();
        assert_eq!(length(&still), (0, 0));
        assert_eq!(length(&file[..40]), length(&file[..40]));
        assert_eq!(length(b"RIFF"), (0, 0));
    }

    #[test]
    fn make_thumbnail_shrinks_large_static_webp() {
        let rgba: Vec<u8> = [10u8, 180, 90, 200].repeat(512 * 512);
        let full = encode_rgba_webp(&rgba, 512, 512, 80.0).expect("full webp");
        let thumb = make_thumbnail(&full, 160).expect("static thumb");
        assert!(!is_animated(&thumb));
        let (mut w, mut h) = (0, 0);
        // SAFETY: `thumb` is a valid WebP slice returned by `make_thumbnail`.
        let ok = unsafe { webp::WebPGetInfo(thumb.as_ptr(), thumb.len(), &mut w, &mut h) };
        assert_ne!(ok, 0);
        assert_eq!((w, h), (160, 160));
    }

    fn build_wzsf(width: u32, height: u32, frames: &[(u32, &[u8])]) -> Vec<u8> {
        let mut out = Vec::new();
        out.extend_from_slice(CUSTOM_STICKER_MAGIC);
        out.extend_from_slice(&width.to_le_bytes());
        out.extend_from_slice(&height.to_le_bytes());
        out.extend_from_slice(&(frames.len() as u32).to_le_bytes());
        for &(ms, rgba) in frames {
            out.extend_from_slice(&ms.to_le_bytes());
            out.extend_from_slice(rgba);
        }
        out
    }

    #[test]
    fn custom_sticker_single_frame_yields_still_rgba() {
        let frame = [10u8, 20, 30, 255].repeat(64 * 64);
        let wzsf = build_wzsf(64, 64, &[(100, &frame)]);
        match encode_custom_sticker(&wzsf, 512, 500 * 1024) {
            Some(WebSticker::Still(rgba)) => assert_eq!(rgba.len(), 512 * 512 * 4),
            other => panic!("expected still sticker, got {other:?}"),
        }
    }

    #[test]
    fn custom_sticker_multi_frame_fits_under_500kb_limit() {
        let mut seed = 0x9e37_79b9_u32;
        let raw_frames: Vec<Vec<u8>> = (0..36)
            .map(|_| {
                let mut pixels = vec![0u8; 512 * 512 * 4];
                for chunk in pixels.as_chunks_mut::<4>().0 {
                    seed ^= seed << 13;
                    seed ^= seed >> 17;
                    seed ^= seed << 5;
                    chunk[0] = seed as u8;
                    chunk[1] = (seed >> 8) as u8;
                    chunk[2] = (seed >> 16) as u8;
                    chunk[3] = 255;
                }
                pixels
            })
            .collect();
        let pairs: Vec<(u32, &[u8])> = raw_frames.iter().map(|f| (83, f.as_slice())).collect();
        let wzsf = build_wzsf(512, 512, &pairs);
        let limit = 500 * 1024;
        match encode_custom_sticker(&wzsf, 512, limit) {
            Some(WebSticker::Animated(webp)) => {
                assert!(
                    is_animated(&webp),
                    "encoded custom sticker must be animated"
                );
                assert!(
                    webp.len() <= limit,
                    "encoded custom sticker {} bytes exceeded {limit}",
                    webp.len()
                );
            }
            other => panic!("expected animated sticker, got {other:?}"),
        }
    }

    #[test]
    fn custom_sticker_six_second_video_animates_and_decodes_frames() {
        let raw_frames: Vec<Vec<u8>> = (0..72)
            .map(|f| {
                let mut pixels = vec![0u8; 512 * 512 * 4];
                let box_x = (f * 6) % 380;
                let box_y = (f * 4) % 380;
                for y in 0..512 {
                    for x in 0..512 {
                        let i = (y * 512 + x) * 4;
                        let in_box = x >= box_x && x < box_x + 120 && y >= box_y && y < box_y + 120;
                        if in_box {
                            pixels[i] = 240;
                            pixels[i + 1] = ((f * 7) % 255) as u8;
                            pixels[i + 2] = 40;
                        } else {
                            pixels[i] = (x / 2) as u8;
                            pixels[i + 1] = (y / 2) as u8;
                            pixels[i + 2] = ((f * 3) % 255) as u8;
                        }
                        pixels[i + 3] = 255;
                    }
                }
                pixels
            })
            .collect();
        let pairs: Vec<(u32, &[u8])> = raw_frames.iter().map(|f| (83, f.as_slice())).collect();
        let wzsf = build_wzsf(512, 512, &pairs);
        let limit = 500 * 1024;
        let webp = match encode_custom_sticker(&wzsf, 512, limit) {
            Some(WebSticker::Animated(webp)) => webp,
            other => panic!("expected animated sticker, got {other:?}"),
        };
        assert!(is_animated(&webp), "6s sticker must be animated WebP");
        assert!(webp.len() <= limit, "sticker {} > {limit}", webp.len());

        let mut anim = Anim::open(webp, 240).expect("Anim::open must decode 6s custom sticker");
        let (w, h) = anim.size();
        let mut buf = vec![0u8; w * h * 4];
        let mut first = Vec::new();
        let mut decoded_frames = 0usize;
        let mut total_ms = 0i32;
        let mut saw_change = false;
        while let Some(ms) = anim.next(&mut buf) {
            decoded_frames += 1;
            total_ms += ms;
            if first.is_empty() {
                first = buf.clone();
            } else if buf != first {
                saw_change = true;
            }
        }
        assert!(
            decoded_frames >= 10,
            "expected >= 10 decoded frames, got {decoded_frames}"
        );
        assert!(saw_change, "decoded frames must visibly animate");
        assert!(
            total_ms >= 2_500,
            "expected >= 2500ms total animation duration, got {total_ms}ms"
        );
    }

    #[test]
    fn custom_sticker_short_two_frame_clip_stays_animated() {
        let f0 = [250u8, 20, 20, 255].repeat(64 * 64);
        let f1 = [20u8, 20, 250, 255].repeat(64 * 64);
        let frames = [(&f0[..], 50i32), (&f1[..], 50i32)];
        let encoded = encode_rgba_animation(&frames, (64, 64), 64, 64, 45.0, 250, 10_000)
            .expect("2-frame animation");
        assert!(
            is_animated(&encoded),
            "2-frame clip must stay animated even when gap > frame duration"
        );
    }

    #[test]
    fn custom_sticker_rejects_malformed_inputs() {
        assert!(encode_custom_sticker(b"BAD!", 512, 500 * 1024).is_none());
        assert!(
            encode_custom_sticker(b"WZSF\x01\0\0\0\x01\0\0\0\x01\0\0\0", 512, 500 * 1024).is_none()
        );
    }
}
