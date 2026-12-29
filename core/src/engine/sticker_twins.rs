//! The same sticker kept twice. A sticker is known by its file, and the same
//! picture goes round in many files: each app or pack that saves it writes
//! its own name into it, or packs it again. The panel shows such twins once,
//! found by what they look like (in the background: see `anim::Look`), and
//! remembered, so the next opening has them together from the start.
use super::*;
use std::collections::{BTreeMap, BTreeSet};
use std::path::Path;

/// Files that show the same picture, each against the one its group is named
/// after. A sticker with no twin isn't in it.
pub(super) type Twins = BTreeMap<String, String>;

/// Where the archive keeps them.
const KEPT_TWINS: &str = "sticker_twins";

/// What each sticker's small picture looks like, by the file's hash: taken
/// once a run.
pub(super) type Looks = Arc<std::sync::Mutex<HashMap<String, Option<crate::anim::Look>>>>;

/// A sticker's file, to be looked at.
pub(super) struct StickerFile {
    pub hash: String,
    pub hex: String,
    pub path: String,
}

pub(super) fn kept_twins(store: &Store) -> Twins {
    store
        .meta(KEPT_TWINS)
        .and_then(|kept| serde_json::from_str(&kept).ok())
        .unwrap_or_default()
}

pub(super) fn keep_twins(store: &Store, twins: &Twins) {
    if let Ok(kept) = serde_json::to_string(twins) {
        let _ = store.set_meta(KEPT_TWINS, &kept);
    }
}

/// The twins among `files` (those with a small picture on disk). One known
/// before that can't be looked at now stays with those it was a twin of.
pub(super) fn find_twins(
    data_dir: &Path,
    files: &[StickerFile],
    looks: &Looks,
    known: &Twins,
) -> Twins {
    let mut looked: Vec<(&StickerFile, crate::anim::Look)> = Vec::new();
    // Looked at, the plain ones (nobody's twin) too.
    let mut seen: HashSet<&str> = HashSet::new();
    for file in files {
        let known = looks
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .get(&file.hash)
            .cloned();
        let look = match known {
            Some(look) => look,
            None => {
                let small = media::sticker_thumb_path(data_dir, &file.hex);
                let Ok(bytes) = std::fs::read(small) else {
                    continue;
                };
                let look = crate::anim::look(&bytes).filter(|look| !look.is_plain());
                looks
                    .lock()
                    .unwrap_or_else(std::sync::PoisonError::into_inner)
                    .insert(file.hash.clone(), look.clone());
                look
            }
        };
        seen.insert(&file.hash);
        if let Some(look) = look {
            looked.push((file, look));
        }
    }
    // Only asked of those that look alike: the whole file is read for it.
    let length = |file: &StickerFile| {
        std::fs::read(&file.path).map_or((0, 0), |bytes| crate::anim::length(&bytes))
    };
    let mut groups: Vec<Vec<usize>> = Vec::new();
    for (at, (file, look)) in looked.iter().enumerate() {
        let alike = groups.iter().position(|group| {
            let (first, its) = &looked[group[0]];
            // One that moves isn't the still picture of it, nor another clip
            // that begins the same.
            look.same(its) && length(file) == length(first)
        });
        match alike {
            Some(group) => groups[group].push(at),
            None => groups.push(vec![at]),
        }
    }
    let mut together: Vec<BTreeSet<&str>> = groups
        .iter()
        .map(|group| group.iter().map(|at| looked[*at].0.hash.as_str()).collect())
        .collect();
    let mut before: BTreeMap<&str, Vec<&str>> = BTreeMap::new();
    for (hash, name) in known {
        before.entry(name).or_default().push(hash);
    }
    for (name, hashes) in before {
        let (here, away): (Vec<&str>, Vec<&str>) =
            hashes.into_iter().partition(|hash| seen.contains(hash));
        if away.is_empty() {
            continue;
        }
        // With the one their group was named after; that one away too, with
        // most of those that were in it.
        let group = together
            .iter()
            .position(|group| group.contains(name))
            .or_else(|| {
                let of_it = |group: &BTreeSet<&str>| {
                    here.iter().filter(|hash| group.contains(*hash)).count()
                };
                (0..together.len())
                    .filter(|at| of_it(&together[*at]) > 0)
                    .max_by_key(|at| (of_it(&together[*at]), std::cmp::Reverse(*at)))
            });
        match group {
            Some(at) => together[at].extend(away),
            None => together.push(away.into_iter().collect()),
        }
    }
    let mut twins = Twins::new();
    for group in together.iter().filter(|group| group.len() > 1) {
        // Named the same however they were come upon: after the first of them.
        let name = group.first().copied().unwrap_or_default();
        for hash in group {
            twins.insert((*hash).to_owned(), name.to_owned());
        }
    }
    twins
}

/// The panel's stickers with each picture once: of twins, a favourite first,
/// then one that is here, then the newest; sent and received when any was.
/// One with a sound isn't its silent twin.
pub(super) fn merge_twins(items: Vec<compose::Kept>, twins: &Twins) -> Vec<compose::Kept> {
    if twins.is_empty() {
        return items;
    }
    let mut groups: HashMap<(String, bool), usize> = HashMap::new();
    let mut merged: Vec<compose::Kept> = Vec::with_capacity(items.len());
    for mut item in items {
        let Some(name) = twins.get(&item.hash) else {
            merged.push(item);
            continue;
        };
        match groups.entry((name.clone(), item.sound)) {
            std::collections::hash_map::Entry::Vacant(first) => {
                first.insert(merged.len());
                merged.push(item);
            }
            std::collections::hash_map::Entry::Occupied(at) => {
                let known = &mut merged[*at.get()];
                let rank = |kept: &compose::Kept| (kept.favorite, !kept.path.is_empty());
                if rank(&item) > rank(known) {
                    std::mem::swap(known, &mut item);
                }
                known.sent |= item.sent;
                known.received |= item.received;
                known.used = known.used.max(item.used);
                known.got = known.got.max(item.got);
                if known.emojis.is_empty() {
                    known.emojis = item.emojis;
                }
                if known.label.is_empty() {
                    known.label = item.label;
                }
            }
        }
    }
    merged
}

impl Engine {
    /// A sticker made a favourite, or no longer one: then its twins aren't
    /// either, or the panel would go on showing it among them. One with a
    /// sound and its silent twin are two stickers there, and here.
    /// The phone is told of each (favorites.rs).
    pub(super) fn favorite_sticker(&mut self, hash: &str, on: bool) {
        self.change_favorite(hash, on);
        if !on && let Some(name) = self.sticker_twins.get(hash) {
            let loud = self.loud_stickers();
            let favorites = self.store.favorite_stickers();
            let twins: Vec<String> = self
                .sticker_twins
                .iter()
                .filter(|(twin, its)| {
                    *its == name
                        && favorites.contains(*twin)
                        && loud.contains(*twin) == loud.contains(hash)
                })
                .map(|(twin, _)| twin.clone())
                .collect();
            for twin in twins {
                self.change_favorite(&twin, false);
            }
        }
        self.invalidate_stickers();
    }

    /// The stickers that have a sound, by their files' hashes.
    fn loud_stickers(&self) -> HashSet<String> {
        use base64::Engine as _;
        use whatsapp_rust::waproto::protobuf::Message as _;
        let sticker = |media: &[u8]| wa::message::StickerMessage::decode_from_slice(media).ok();
        let sent = self
            .store
            .media_of_kind("sticker", 3000, false, true)
            .unwrap_or_default()
            .into_iter()
            .filter_map(|(_, _, media, ..)| {
                let sticker = sticker(&media).filter(|it| media::sticker_sound(it).is_some())?;
                let hash = sticker.file_sha256.as_deref()?;
                Some(base64::engine::general_purpose::STANDARD.encode(hash))
            });
        let known = self
            .store
            .sticker_files()
            .into_iter()
            .filter(|(_, media, ..)| {
                sticker(media).is_some_and(|it| media::sticker_sound(&it).is_some())
            })
            .map(|(hash, ..)| hash);
        sent.chain(known).collect()
    }

    /// The panel's stickers fetched ahead are here, all of them: the same
    /// picture among them is looked for now, not at the next start.
    pub(super) fn look_at_fetched_stickers(&mut self) {
        let Some(cached) = self.cached_stickers.as_ref().filter(|cached| {
            self.stickers_came
                && !cached.iter().any(|item| {
                    self.media_in_flight
                        .contains(&(item.chat.clone(), item.id.clone()))
                })
        }) else {
            return;
        };
        let files = cached
            .iter()
            .filter(|item| !item.path.is_empty())
            .filter_map(|item| {
                Some(StickerFile {
                    hash: item.hash.clone(),
                    hex: media::sticker_hash_base64_to_hex(&item.hash)?,
                    path: item.path.clone(),
                })
            })
            .collect();
        self.stickers_came = false;
        self.warm_sticker_thumbs(Vec::new(), files);
    }

    /// The background's look at the stickers is done: the panel's list is
    /// made again when there is something new in it. Not those of an account
    /// that was unlinked meanwhile (`looks` are its own).
    pub(super) fn stickers_looked_at(&mut self, twins: Twins, looks: &Looks) {
        if twins == self.sticker_twins || !Arc::ptr_eq(looks, &self.sticker_looks) {
            return;
        }
        keep_twins(&self.store, &twins);
        self.sticker_twins = twins;
        if self.cached_stickers.take().is_some() {
            self.emit_kept("sticker");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::engine::compose::tests::kept;

    fn twins(of: &[(&str, &str)]) -> Twins {
        of.iter()
            .map(|(hash, name)| ((*hash).to_owned(), (*name).to_owned()))
            .collect()
    }

    #[test]
    fn twins_are_shown_once_with_what_is_known_of_each() {
        let here = |mut item: compose::Kept| {
            item.path = format!("{}.webp", item.id);
            item
        };
        let items = vec![
            here(kept("newest", None, Some(90), false)),
            kept("alone", Some(80), None, false),
            here(kept("sent", Some(70), None, false)),
            kept("favourite", None, Some(5), true),
        ];
        let known = twins(&[
            ("newest", "favourite"),
            ("sent", "favourite"),
            ("favourite", "favourite"),
        ]);
        let shown = merge_twins(items, &known);
        assert_eq!(shown.len(), 2);
        // The favourite's own file: what takes it off the favourites again.
        assert_eq!(shown[0].hash, "favourite");
        assert!(shown[0].favorite && shown[0].sent && shown[0].received);
        assert_eq!((shown[0].used, shown[0].got), (70, 90));
        assert_eq!(shown[1].hash, "alone");
    }

    #[test]
    fn a_sticker_off_the_favourites_takes_its_twins_with_it() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let known = twins(&[("a", "a"), ("b", "a"), ("c", "c"), ("d", "c")]);
        keep_twins(&store, &known);
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let emit = Emitter::new(|_| {});
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        // Known from the start of the next run.
        assert_eq!(engine.sticker_twins, known);
        for hash in ["a", "b", "c"] {
            engine.favorite_sticker(hash, true);
        }
        engine.favorite_sticker("b", false);
        assert_eq!(
            engine.store.favorite_stickers(),
            HashSet::from(["c".to_owned()])
        );
    }

    #[test]
    fn a_silent_sticker_off_the_favourites_leaves_the_one_with_a_sound() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let file = |shade: u8, sound: bool| {
            use base64::Engine as _;
            use whatsapp_rust::waproto::protobuf::Message as _;
            let mut sticker = wa::message::StickerMessage::default();
            sticker.file_sha256 = Some(vec![shade; 32]);
            if sound {
                sticker.audio = Some(wa::message::sticker_message::Audio::AudioMessage(Box::new(
                    wa::message::AudioMessage::default(),
                )));
            }
            let hash = base64::engine::general_purpose::STANDARD.encode([shade; 32]);
            store
                .set_sticker_file(&hash, &sticker.encode_to_vec(), 1)
                .unwrap();
            hash
        };
        let (silent, again, loud) = (file(1, false), file(2, false), file(3, true));
        keep_twins(
            &store,
            &twins(&[(&silent, &silent), (&again, &silent), (&loud, &silent)]),
        );
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let emit = Emitter::new(|_| {});
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        for hash in [&silent, &again, &loud] {
            engine.favorite_sticker(hash, true);
        }
        engine.favorite_sticker(&silent, false);
        assert_eq!(
            engine.store.favorite_stickers(),
            HashSet::from([loud.clone()])
        );
        // An unlinked account's: they aren't the next one's.
        let found = twins(&[("a", "a"), ("b", "a")]);
        engine.stickers_looked_at(found.clone(), &Looks::default());
        assert_ne!(engine.sticker_twins, found);
        let looks = engine.sticker_looks.clone();
        engine.stickers_looked_at(found.clone(), &looks);
        assert_eq!(engine.sticker_twins, found);
    }

    #[test]
    fn a_sound_stickers_silent_twin_stays() {
        let mut loud = kept("loud", Some(2), None, false);
        loud.sound = true;
        let items = vec![loud, kept("silent", Some(1), None, false)];
        let known = twins(&[("loud", "loud"), ("silent", "loud")]);
        assert_eq!(merge_twins(items, &known).len(), 2);
    }

    #[test]
    fn stickers_that_look_the_same_are_twins() {
        let dir = std::env::temp_dir().join(format!("winzap-twins-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(dir.join("stickers")).unwrap();
        let picture = |shade: u8, corner: u8| {
            let side = 512usize;
            let mut rgba = Vec::with_capacity(side * side * 4);
            for y in 0..side {
                for x in 0..side {
                    let near = x < 100 && y < 100;
                    let red = if near { corner } else { (x / 2) as u8 };
                    rgba.extend_from_slice(&[red, (y / 2) as u8, shade, 255]);
                }
            }
            compose::encode_sticker(&rgba).unwrap()
        };
        let file = |hash: &str, bytes: &[u8]| {
            let path = dir.join("stickers").join(format!("{hash}.webp"));
            std::fs::write(&path, bytes).unwrap();
            media::ensure_sticker_thumb_from_file(&dir, &path, hash).unwrap();
            StickerFile {
                hash: hash.to_owned(),
                hex: hash.to_owned(),
                path: path.to_string_lossy().into_owned(),
            }
        };
        let files = [
            file("b", &picture(40, 0)),
            file("other", &picture(40, 255)),
            file("a", &picture(41, 0)),
        ];
        let looks = Looks::default();
        // One whose file isn't here stays with what it was known to be; one
        // found not to be a twin after all doesn't.
        let before = twins(&[("gone", "a"), ("other", "a")]);
        let found = find_twins(&dir, &files, &looks, &before);
        assert_eq!(found, twins(&[("a", "a"), ("b", "a"), ("gone", "a")]));
        // Only some of a group are here: it stays the one group.
        let [b, other, a] = files;
        let known = twins(&[("0", "0"), ("a", "0"), ("b", "0")]);
        let both = [b, a];
        assert_eq!(find_twins(&dir, &both, &looks, &known), known);
        assert_eq!(find_twins(&dir, &both[..1], &looks, &known), known);
        // Looked at once: the second time without their pictures.
        let _ = std::fs::remove_dir_all(&dir);
        let [b, a] = both;
        let files = [b, other, a];
        assert_eq!(find_twins(&dir, &files, &looks, &before), found);
        // Never looked at, and no picture to look at now: as they were known.
        let unseen = Looks::default();
        assert_eq!(find_twins(&dir, &files, &unseen, &found), found);
    }
}
