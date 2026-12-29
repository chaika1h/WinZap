//! The map that goes with a place we send, as a phone sends one with its own:
//! the squares of OpenStreetMap's round it, for the app to draw.
//!
//! Its server is there for everybody, and has rules for being used
//! (<https://operations.osmfoundation.org/policies/tiles/>): it is told that it
//! is WinZap who asks, only for what is about to be seen, two at a time, and
//! what came is kept for as long as it says. That is in a database of its own,
//! under the archive's key, since which squares they are says where somebody
//! was; and not in the archive, or its backups would have them.

use std::path::Path;

use rusqlite::{Connection, OptionalExtension, params};

use super::*;

const USER_AGENT: &str = concat!(
    "WinZap/",
    env!("CARGO_PKG_VERSION"),
    " (+https://github.com/chaika1h/WinZap)"
);

/// A square's side, in pixels.
const SIDE: i64 = 256;
/// How long one is kept when its server doesn't say, as its rules have it.
const WEEK: i64 = 7 * 24 * 60 * 60;
const LONGEST: i64 = 60 * 24 * 60 * 60;
/// How many are kept: some dozens of places.
const MOST_KEPT: i64 = 300;
const MOST_BYTES: u64 = 512 * 1024;
/// Asked for at once.
const AT_ONCE: usize = 2;

/// A map to be drawn, of the app's size.
#[derive(Clone, Copy, Debug, Deserialize)]
pub struct MapRequest {
    /// Given back with the answer.
    pub id: u32,
    pub latitude: f64,
    pub longitude: f64,
    pub zoom: u8,
    pub width: u32,
    pub height: u32,
}

/// One of its squares, and where on the picture its corner goes.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct Square {
    zoom: u8,
    x: i64,
    y: i64,
    left: i64,
    top: i64,
}

#[derive(Debug, Serialize)]
pub(super) struct MapPiece {
    left: i64,
    top: i64,
    /// PNG, in base64.
    png: String,
}

/// What the server says to being asked for one.
#[derive(Clone, Debug, PartialEq, Eq)]
enum Answer {
    New {
        png: Vec<u8>,
        tag: String,
        lasts: i64,
    },
    /// The one we have is still it.
    Same { lasts: i64 },
    /// Nothing that can be used.
    Nothing,
}

impl Engine {
    /// Answered with a `map` event, with no pieces when it isn't whole.
    pub(super) fn draw_map(&self, request: MapRequest) {
        let (dir, key, emit) = (self.dir.clone(), self.key.clone(), self.emit.clone());
        tokio::task::spawn_blocking(move || {
            use base64::Engine as _;
            let squares = squares_of(request);
            let found = gather(open(&dir, &key).as_ref(), &squares, now(), &ask);
            let pieces = squares
                .iter()
                .zip(found.unwrap_or_default())
                .map(|(square, png)| MapPiece {
                    left: square.left,
                    top: square.top,
                    png: base64::engine::general_purpose::STANDARD.encode(png),
                })
                .collect();
            emit.emit(&Event::Map {
                id: request.id,
                pieces,
            });
        });
    }
}

/// The squares a picture is made of, with the place in its middle.
fn squares_of(request: MapRequest) -> Vec<Square> {
    let zoom = request.zoom.min(17);
    let around = 1_i64 << zoom;
    let whole = (around * SIDE) as f64;
    // Web Mercator, which ends a little short of the poles.
    let north = request.latitude.clamp(-85.05, 85.05).to_radians();
    let across = (request.longitude + 180.0) / 360.0 * whole;
    let down = (1.0 - north.tan().asinh() / std::f64::consts::PI) / 2.0 * whole;
    let (wide, high) = (
        i64::from(request.width.clamp(1, 1024)),
        i64::from(request.height.clamp(1, 1024)),
    );
    let left = across.round() as i64 - wide / 2;
    let top = down.round() as i64 - high / 2;
    let mut squares = Vec::new();
    for y in top.div_euclid(SIDE)..=(top + high - 1).div_euclid(SIDE) {
        for x in left.div_euclid(SIDE)..=(left + wide - 1).div_euclid(SIDE) {
            if (0..around).contains(&y) {
                squares.push(Square {
                    zoom,
                    x: x.rem_euclid(around),
                    y,
                    left: x * SIDE - left,
                    top: y * SIDE - top,
                });
            }
        }
    }
    squares
}

/// The pictures of these squares, those kept here or asked for; none at all
/// when one of them can't be had, for a map with a hole in it is none.
fn gather(
    kept: Option<&Connection>,
    squares: &[Square],
    now: i64,
    ask: &(dyn Fn(Square, &str) -> Answer + Sync),
) -> Option<Vec<Vec<u8>>> {
    let known: Vec<Option<(Vec<u8>, String, i64)>> = squares
        .iter()
        .map(|square| kept.and_then(|db| recall(db, *square).ok().flatten()))
        .collect();
    let old: Vec<usize> = (0..squares.len())
        .filter(|&at| known[at].as_ref().is_none_or(|(_, _, until)| *until <= now))
        .collect();
    let mut answers: Vec<(usize, Answer)> = Vec::with_capacity(old.len());
    std::thread::scope(|scope| {
        let known = &known;
        let each = old.chunks(old.len().div_ceil(AT_ONCE).max(1));
        let asking: Vec<_> = each
            .map(|some| {
                scope.spawn(move || {
                    let tag = |at: usize| known[at].as_ref().map_or("", |(_, tag, _)| tag);
                    let answer = |&at: &usize| (at, ask(squares[at], tag(at)));
                    some.iter().map(answer).collect::<Vec<_>>()
                })
            })
            .collect();
        for one in asking {
            answers.extend(one.join().unwrap_or_default());
        }
    });
    let mut found: Vec<Option<Vec<u8>>> = known
        .into_iter()
        .map(|known| known.map(|(png, _, _)| png))
        .collect();
    for (at, answer) in answers {
        let written = match answer {
            Answer::New { png, tag, lasts } => {
                let written = kept.map(|db| keep(db, squares[at], &png, &tag, now + lasts));
                found[at] = Some(png);
                written
            }
            Answer::Same { lasts } => kept.map(|db| renew(db, squares[at], now + lasts)),
            // An old one is better than none.
            Answer::Nothing => None,
        };
        if let Some(Err(error)) = written {
            log::info!("a piece of a map not kept: {error}");
        }
    }
    found.into_iter().collect()
}

fn ask(square: Square, tag: &str) -> Answer {
    static AGENT: std::sync::OnceLock<ureq::Agent> = std::sync::OnceLock::new();
    let agent = AGENT.get_or_init(|| {
        link_preview::public_agent(
            ureq::Agent::config_builder()
                .timeout_global(Some(std::time::Duration::from_secs(8)))
                .max_redirects(0)
                .https_only(true)
                .http_status_as_error(false)
                .user_agent(USER_AGENT)
                .build(),
        )
    });
    let mut request = agent.get(address(square));
    if !tag.is_empty() {
        request = request.header("If-None-Match", tag);
    }
    let Ok(mut response) = request.call() else {
        return Answer::Nothing;
    };
    let said = |name: &str| {
        let value = response.headers().get(name)?;
        Some(value.to_str().ok()?.to_owned())
    };
    let lasts = lasts(&said("cache-control").unwrap_or_default());
    let tag = said("etag").unwrap_or_default();
    match response.status().as_u16() {
        304 => Answer::Same { lasts },
        200 => match response
            .body_mut()
            .with_config()
            .limit(MOST_BYTES)
            .read_to_vec()
        {
            Ok(png) if crate::shape::size(&png) == Some((SIDE as u32, SIDE as u32)) => {
                Answer::New { png, tag, lasts }
            }
            _ => Answer::Nothing,
        },
        status => {
            log::info!("a map's piece not given: HTTP {status}");
            Answer::Nothing
        }
    }
}

fn address(square: Square) -> String {
    let Square { zoom, x, y, .. } = square;
    format!("https://tile.openstreetmap.org/{zoom}/{x}/{y}.png")
}

/// For how many seconds it may be kept without asking again.
fn lasts(cache_control: &str) -> i64 {
    cache_control
        .split(',')
        .find_map(|part| part.trim().strip_prefix("max-age=")?.parse::<i64>().ok())
        .map_or(WEEK, |seconds| seconds.clamp(0, LONGEST))
}

// --- those kept -------------------------------------------------------------

/// They can be asked for again, unlike the archive: what can't be read is
/// begun anew. None, and they aren't kept.
fn open(dir: &Path, key: &crate::vault::DbKey) -> Option<Connection> {
    let ready = || -> rusqlite::Result<Connection> {
        let db = crate::vault::connect(&dir.join(FILE), key)?;
        db.execute_batch(
            "CREATE TABLE IF NOT EXISTS squares (
                 zoom  INTEGER NOT NULL,
                 x     INTEGER NOT NULL,
                 y     INTEGER NOT NULL,
                 png   BLOB NOT NULL,
                 tag   TEXT NOT NULL,
                 until INTEGER NOT NULL,
                 PRIMARY KEY (zoom, x, y)
             ) WITHOUT ROWID;",
        )?;
        Ok(db)
    };
    match ready() {
        Err(rusqlite::Error::SqliteFailure(error, _))
            if error.code == rusqlite::ErrorCode::NotADatabase
                || error.code == rusqlite::ErrorCode::DatabaseCorrupt =>
        {
            forget(dir);
            ready().ok()
        }
        other => other.ok(),
    }
}

pub(super) const FILE: &str = "maps.db";

/// Another account's: where somebody was goes with them.
pub(super) fn forget(dir: &Path) {
    for name in [FILE, "maps.db-journal"] {
        let _ = std::fs::remove_file(dir.join(name));
    }
}

fn recall(db: &Connection, square: Square) -> rusqlite::Result<Option<(Vec<u8>, String, i64)>> {
    db.query_row(
        "SELECT png, tag, until FROM squares WHERE zoom = ?1 AND x = ?2 AND y = ?3",
        params![square.zoom, square.x, square.y],
        |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)),
    )
    .optional()
}

fn keep(
    db: &Connection,
    square: Square,
    png: &[u8],
    tag: &str,
    until: i64,
) -> rusqlite::Result<()> {
    db.execute(
        "INSERT OR REPLACE INTO squares (zoom, x, y, png, tag, until)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6)",
        params![square.zoom, square.x, square.y, png, tag, until],
    )?;
    db.execute(
        "DELETE FROM squares WHERE (zoom, x, y) NOT IN
             (SELECT zoom, x, y FROM squares ORDER BY until DESC LIMIT ?1)",
        [MOST_KEPT],
    )?;
    Ok(())
}

fn renew(db: &Connection, square: Square, until: i64) -> rusqlite::Result<()> {
    db.execute(
        "UPDATE squares SET until = ?4 WHERE zoom = ?1 AND x = ?2 AND y = ?3",
        params![square.zoom, square.x, square.y, until],
    )?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use std::sync::Mutex;

    use super::*;

    const ISTANBUL: MapRequest = MapRequest {
        id: 1,
        latitude: 41.0082,
        longitude: 28.9784,
        zoom: 16,
        width: 420,
        height: 225,
    };

    #[test]
    fn the_place_is_in_the_middle_of_its_squares() {
        let squares = squares_of(ISTANBUL);
        // As OpenStreetMap's own formula has it.
        let (x, y) = (38043, 24569);
        let own = squares.iter().find(|one| (one.x, one.y) == (x, y)).unwrap();
        assert!(own.left <= 210 && own.left + SIDE > 210, "{own:?}");
        assert!(own.top <= 112 && own.top + SIDE > 112, "{own:?}");
        // They cover all of it, once.
        for (left, top) in [(0, 0), (419, 0), (0, 224), (419, 224), (210, 112)] {
            let over = |one: &&Square| {
                (one.left..one.left + SIDE).contains(&left)
                    && (one.top..one.top + SIDE).contains(&top)
            };
            assert_eq!(squares.iter().filter(over).count(), 1, "{left},{top}");
        }
        assert!(squares.len() <= 6);
        assert_eq!(
            address(*own),
            "https://tile.openstreetmap.org/16/38043/24569.png"
        );
    }

    #[test]
    fn the_worlds_edges_have_a_map_too() {
        let at = |latitude, longitude| {
            squares_of(MapRequest {
                latitude,
                longitude,
                ..ISTANBUL
            })
        };
        // Round the date line, and no square past a pole.
        let east = at(0.0, 180.0);
        assert!(east.iter().any(|one| one.x == 0) && east.iter().any(|one| one.x == 65535));
        for (north, line) in [(90.0, 0.0), (-90.0, 0.0), (89.0, -180.0)] {
            let squares = at(north, line);
            assert!(!squares.is_empty());
            assert!(squares.iter().all(|one| (0..65536).contains(&one.y)));
        }
    }

    #[test]
    fn a_square_is_asked_for_again_when_its_time_is_over() {
        let dir = std::env::temp_dir().join(format!("winzap-maps-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        forget(&dir);
        let key = crate::vault::DbKey::for_tests(31);
        let squares = squares_of(ISTANBUL);
        let asked = Mutex::new(Vec::<String>::new());
        let times = |answer: Answer, now: i64| {
            asked.lock().unwrap().clear();
            let found = gather(open(&dir, &key).as_ref(), &squares, now, &|_, tag| {
                asked.lock().unwrap().push(tag.to_owned());
                answer.clone()
            });
            (found, asked.lock().unwrap().clone())
        };
        let new = |png: &[u8]| Answer::New {
            png: png.to_vec(),
            tag: "\"one\"".into(),
            lasts: 100,
        };
        let all = |png: &[u8]| Some(vec![png.to_vec(); squares.len()]);

        // Nothing here and none to be had: no map.
        assert_eq!(times(Answer::Nothing, 0).0, None);
        assert_eq!(
            times(new(b"a"), 0),
            (all(b"a"), vec![String::new(); squares.len()])
        );
        assert_eq!(times(new(b"b"), 99), (all(b"a"), vec![]));
        // Then with the tag of the one that is here.
        let (found, tags) = times(Answer::Same { lasts: 50 }, 100);
        assert_eq!(found, all(b"a"));
        assert_eq!(tags, vec!["\"one\"".to_owned(); squares.len()]);
        assert_eq!(times(new(b"b"), 149).1.len(), 0);
        // With no network an old one does.
        assert_eq!(times(Answer::Nothing, 150).0, all(b"a"));
        assert_eq!(times(new(b"b"), 150).0, all(b"b"));

        // Its file says nothing without the key, and another key begins anew.
        let file = std::fs::read(dir.join(FILE)).unwrap();
        assert!(!file.starts_with(b"SQLite format 3"));
        let other = crate::vault::DbKey::for_tests(32);
        let db = open(&dir, &other).unwrap();
        assert_eq!(recall(&db, squares[0]).unwrap(), None);
        drop(db);
        forget(&dir);
        assert!(!dir.join(FILE).exists());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn only_so_many_are_kept() {
        let db = Connection::open_in_memory().unwrap();
        db.execute_batch(
            "CREATE TABLE squares (zoom INTEGER, x INTEGER, y INTEGER, png BLOB, tag TEXT,
                                   until INTEGER, PRIMARY KEY (zoom, x, y));",
        )
        .unwrap();
        let square = squares_of(ISTANBUL)[0];
        for x in 0..MOST_KEPT + 5 {
            keep(&db, Square { x, ..square }, b"a", "", x).unwrap();
        }
        let first = Square { x: 4, ..square };
        assert_eq!(recall(&db, first).unwrap(), None);
        assert!(recall(&db, Square { x: 5, ..square }).unwrap().is_some());
    }

    #[test]
    fn its_server_says_how_long_it_lasts() {
        assert_eq!(lasts("max-age=3600, stale-while-revalidate=604800"), 3600);
        assert_eq!(lasts("public, max-age=0"), 0);
        assert_eq!(lasts("max-age=99999999999"), LONGEST);
        assert_eq!(lasts("public"), WEEK);
        assert_eq!(lasts(""), WEEK);
        assert!(USER_AGENT.starts_with("WinZap/0."));
    }
}
