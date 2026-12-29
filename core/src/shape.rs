//! How large a picture is, told from the first bytes of its file, before
//! anything decodes it. A few kilobytes can hold a picture of a billion
//! pixels in one colour, which would take gigabytes of memory to show.

/// The most a photo or sticker may have: far more than WhatsApp's own apps
/// send, and 200 MB once decoded.
pub(crate) const MOST_PIXELS: u64 = 50_000_000;
/// The most a small preview may have.
pub(crate) const MOST_PREVIEW_PIXELS: u64 = 4_000_000;

/// Whether a picture can be decoded without worry. One of a kind that isn't
/// known here is left to whatever decodes it.
pub(crate) fn bearable(bytes: &[u8], most: u64) -> bool {
    size(bytes).is_none_or(|(wide, high)| u64::from(wide) * u64::from(high) <= most)
}

/// The same of what somebody sent as a photo or a sticker, which Windows
/// decodes by what is in it, not by what it is called: one of a kind
/// WhatsApp's don't have (a TIFF of a few kilobytes and a billion pixels)
/// isn't bearable.
pub(crate) fn known_and_bearable(bytes: &[u8], most: u64) -> bool {
    size(bytes).is_some() && bearable(bytes, most)
}

/// A JPEG's, PNG's, WebP's, GIF's or BMP's width and height.
pub(crate) fn size(bytes: &[u8]) -> Option<(u32, u32)> {
    if bytes.starts_with(&[0xFF, 0xD8]) {
        return jpeg(bytes);
    }
    if bytes.starts_with(b"\x89PNG\r\n\x1a\n") {
        return Some((big32(bytes, 16)?, big32(bytes, 20)?));
    }
    if bytes.starts_with(b"GIF8") {
        return gif(bytes);
    }
    if bytes.starts_with(b"BM") {
        let dib = little32(bytes, 14)?;
        let (wide, high) = if dib == 12 {
            (little16(bytes, 18)?, little16(bytes, 20)?)
        } else if dib >= 40 {
            let w = little32(bytes, 18)? as i32;
            let h = little32(bytes, 22)? as i32;
            (w.unsigned_abs(), h.unsigned_abs())
        } else {
            return None;
        };
        return (wide > 0 && high > 0).then_some((wide, high));
    }
    if bytes.starts_with(b"RIFF") && bytes.get(8..12)? == b"WEBP" {
        return webp(bytes);
    }
    None
}

/// Its frame's header comes after however many other parts (the camera's
/// notes, a colour profile, a smaller picture).
fn jpeg(bytes: &[u8]) -> Option<(u32, u32)> {
    let mut at = 2;
    loop {
        while *bytes.get(at)? != 0xFF {
            at += 1;
        }
        while *bytes.get(at)? == 0xFF {
            at += 1;
        }
        let kind = bytes[at];
        at += 1;
        match kind {
            0xC0..=0xC3 | 0xC5..=0xC7 | 0xC9..=0xCB | 0xCD..=0xCF => {
                let high = big16(bytes, at + 3)?;
                let wide = big16(bytes, at + 5)?;
                // A 0 height defers size to a later DNL marker; refuse it rather
                // than treating wide * 0 as tiny.
                return (wide > 0 && high > 0).then_some((wide, high));
            }
            // With nothing in them.
            0x01 | 0xD0..=0xD8 => {}
            // The picture itself, with no header before it.
            0xD9 | 0xDA => return None,
            _ => {
                let len = big16(bytes, at)? as usize;
                if len < 2 {
                    return None;
                }
                at += len;
            }
        }
    }
}

/// The largest of its screen and its pictures: one may be larger than the
/// screen it is to be shown on, and is decoded whole all the same.
fn gif(bytes: &[u8]) -> Option<(u32, u32)> {
    let (mut wide, mut high) = (little16(bytes, 6)?, little16(bytes, 8)?);
    // How long the colours after a header or a picture's own are.
    let colours = |packed: u8| {
        if packed & 0x80 == 0 {
            0
        } else {
            3 << ((packed & 7) + 1)
        }
    };
    let mut at = 13 + bytes.get(10).map_or(0, |packed| colours(*packed));
    // Cut short, what there is of it says enough.
    let blocks = |mut at: usize| loop {
        match bytes.get(at) {
            Some(0) => break Some(at + 1),
            Some(long) => at += 1 + usize::from(*long),
            None => break None,
        }
    };
    loop {
        let next = match bytes.get(at) {
            Some(0x21) => blocks(at + 2),
            Some(0x2C) => {
                let (Some(w), Some(h), Some(packed)) = (
                    little16(bytes, at + 5),
                    little16(bytes, at + 7),
                    bytes.get(at + 9),
                ) else {
                    break;
                };
                (wide, high) = (wide.max(w), high.max(h));
                blocks(at + 10 + colours(*packed) + 1)
            }
            _ => None,
        };
        match next {
            Some(next) => at = next,
            None => break,
        }
    }
    Some((wide, high))
}

fn webp(bytes: &[u8]) -> Option<(u32, u32)> {
    match bytes.get(12..16)? {
        b"VP8X" => {
            let (mut wide, mut high) = (little24(bytes, 24)? + 1, little24(bytes, 27)? + 1);
            // Extended WebP can wrap frames or still bitstreams larger than the
            // declared canvas; scan subsequent RIFF chunks and keep the largest.
            let mut at = 12usize;
            while let (Some(tag), Some(chunk_len)) =
                (bytes.get(at..at + 4), little32(bytes, at + 4))
            {
                let payload = at + 8;
                let chunk_end = payload.saturating_add(chunk_len as usize);
                match tag {
                    b"ANMF" => {
                        if let (Some(w), Some(h)) =
                            (little24(bytes, payload + 6), little24(bytes, payload + 9))
                        {
                            wide = wide.max(w + 1);
                            high = high.max(h + 1);
                        }
                    }
                    b"VP8L" => {
                        if let Some(packed) = little32(bytes, payload + 1) {
                            wide = wide.max((packed & 0x3FFF) + 1);
                            high = high.max(((packed >> 14) & 0x3FFF) + 1);
                        }
                    }
                    b"VP8 " => {
                        if let (Some(w), Some(h)) =
                            (little16(bytes, payload + 6), little16(bytes, payload + 8))
                        {
                            wide = wide.max(w & 0x3FFF);
                            high = high.max(h & 0x3FFF);
                        }
                    }
                    _ => {}
                }
                let padded = chunk_end.saturating_add(chunk_len as usize & 1);
                if padded <= at || padded > bytes.len() {
                    break;
                }
                at = padded;
            }
            Some((wide, high))
        }
        b"VP8L" => {
            let packed = little32(bytes, 21)?;
            Some(((packed & 0x3FFF) + 1, (packed >> 14 & 0x3FFF) + 1))
        }
        b"VP8 " => Some((little16(bytes, 26)? & 0x3FFF, little16(bytes, 28)? & 0x3FFF)),
        _ => None,
    }
}

fn big16(bytes: &[u8], at: usize) -> Option<u32> {
    Some(u32::from(*bytes.get(at)?) << 8 | u32::from(*bytes.get(at + 1)?))
}

fn big32(bytes: &[u8], at: usize) -> Option<u32> {
    Some(big16(bytes, at)? << 16 | big16(bytes, at + 2)?)
}

fn little16(bytes: &[u8], at: usize) -> Option<u32> {
    Some(u32::from(*bytes.get(at)?) | u32::from(*bytes.get(at + 1)?) << 8)
}

fn little24(bytes: &[u8], at: usize) -> Option<u32> {
    Some(little16(bytes, at)? | u32::from(*bytes.get(at + 2)?) << 16)
}

fn little32(bytes: &[u8], at: usize) -> Option<u32> {
    Some(little16(bytes, at)? | little16(bytes, at + 2)? << 16)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn each_kind_says_its_size() {
        let mut png = b"\x89PNG\r\n\x1a\n\0\0\0\rIHDR".to_vec();
        png.extend_from_slice(&[0, 1, 0, 0, 0, 0, 0x80, 0]);
        assert_eq!(size(&png), Some((65536, 32768)));
        assert_eq!(size(b"GIF89a\x40\x01\xF0\x00"), Some((320, 240)));
        // The camera's notes first, with a smaller picture's header in them.
        let mut jpeg = vec![0xFF, 0xD8, 0xFF, 0xE1, 0, 13];
        jpeg.extend_from_slice(&[0xFF, 0xC0, 0, 17, 8, 0, 10, 0, 10, 3, 1]);
        jpeg.extend_from_slice(&[0xFF, 0xFF, 0xC2, 0, 17, 8, 0x04, 0x38, 0x07, 0x80, 3]);
        assert_eq!(size(&jpeg), Some((1920, 1080)));
        let mut webp = b"RIFF\0\0\0\0WEBPVP8X\x0A\0\0\0\0\0\0\0".to_vec();
        webp.extend_from_slice(&[0xFF, 0x3F, 0, 0xFF, 0x3F, 0]);
        assert_eq!(size(&webp), Some((16384, 16384)));
        let mut still = b"RIFF\0\0\0\0WEBPVP8L\0\0\0\0\x2F".to_vec();
        still.extend_from_slice(&(511u32 | 255 << 14).to_le_bytes());
        assert_eq!(size(&still), Some((512, 256)));
    }

    #[test]
    fn a_huge_picture_in_a_few_bytes_is_told() {
        let mut webp = b"RIFF\0\0\0\0WEBPVP8X\x0A\0\0\0\0\0\0\0".to_vec();
        webp.extend_from_slice(&[0xFF, 0x3F, 0, 0xFF, 0x3F, 0]);
        assert!(!bearable(&webp, MOST_PIXELS));
        assert!(bearable(b"GIF89a\x40\x01\xF0\x00", MOST_PREVIEW_PIXELS));
        // Cut short, or of no kind known here: for the decoder to say.
        assert!(bearable(&webp[..20], MOST_PIXELS));
        assert!(bearable(b"", MOST_PIXELS));
        assert!(bearable(&[0xFF, 0xD8, 0xFF], MOST_PIXELS));
        // Not so of what is sent as a photo.
        assert!(!known_and_bearable(b"II*\0\x08\0\0\0", MOST_PIXELS));
        assert!(!known_and_bearable(&webp, MOST_PIXELS));
        assert!(known_and_bearable(b"GIF89a\x40\x01\xF0\x00", MOST_PIXELS));
    }

    #[test]
    fn a_gifs_pictures_count_too() {
        // A small screen with three colours, a comment, then two pictures.
        let mut gif = b"GIF89a\x0A\0\x0A\0\x80\0\0".to_vec();
        gif.extend_from_slice(&[0; 6]);
        gif.extend_from_slice(&[0x21, 0xFE, 2, b'h', b'i', 0]);
        gif.extend_from_slice(&[0x2C, 0, 0, 0, 0, 5, 0, 5, 0, 0, 2, 1, 0, 0]);
        gif.extend_from_slice(&[0x2C, 0, 0, 0, 0, 0x60, 0xEA, 0x60, 0xEA, 0x80]);
        assert_eq!(size(&gif), Some((60000, 60000)));
        assert!(!bearable(&gif, MOST_PIXELS));
    }

    #[test]
    fn zero_height_jpeg_core_bmp_and_oversized_webp_frames_are_caught() {
        // JPEG SOF0 with height 0 (deferred to DNL) is refused.
        let dnl_jpeg = [0xFF, 0xD8, 0xFF, 0xC0, 0, 11, 8, 0, 0, 0x04, 0x00, 1];
        assert_eq!(size(&dnl_jpeg), None);
        assert!(!known_and_bearable(&dnl_jpeg, MOST_PIXELS));

        // 12-byte BITMAPCOREHEADER BMP (width=320, height=240).
        let mut bmp = vec![0u8; 26];
        bmp[0..2].copy_from_slice(b"BM");
        bmp[14..18].copy_from_slice(&12u32.to_le_bytes());
        bmp[18..20].copy_from_slice(&320u16.to_le_bytes());
        bmp[20..22].copy_from_slice(&240u16.to_le_bytes());
        assert_eq!(size(&bmp), Some((320, 240)));

        // Small 10x10 VP8X canvas carrying a 16384x16384 ANMF frame.
        let mut webp = b"RIFF\0\0\0\0WEBPVP8X\x0A\0\0\0\x02\0\0\0".to_vec();
        webp.extend_from_slice(&[9, 0, 0, 9, 0, 0]);
        webp.extend_from_slice(b"ANMF");
        webp.extend_from_slice(&16u32.to_le_bytes());
        webp.extend_from_slice(&[0, 0, 0, 0, 0, 0, 0xFF, 0x3F, 0, 0xFF, 0x3F, 0, 0, 0, 0, 0]);
        assert_eq!(size(&webp), Some((16384, 16384)));
        assert!(!known_and_bearable(&webp, MOST_PIXELS));
    }
}
