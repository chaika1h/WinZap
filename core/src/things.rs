//! What a search shows of a message by itself, for it to be copied: the IBANs
//! in it, or the e-mail addresses.

use std::ops::Range;

use crate::store::Only;

/// How much of what else a message says goes with them: more than is seen, for
/// a word that is searched for to be in it.
const REST: usize = 600;

/// Words that only say what comes after them.
const SAYS_WHAT: [&str; 6] = ["iban", "mail", "e-mail", "email", "e-posta", "eposta"];

/// What was looked for in a message.
#[derive(Debug, Default, PartialEq, Eq)]
pub struct Things {
    /// Once each, in one piece.
    pub list: Vec<String>,
    /// What else it says, on one line.
    pub rest: String,
}

impl Things {
    pub fn of(text: &str, only: Only) -> Self {
        let found = things_in(text, only);
        let rest = rest_of(text, &found);
        let mut list: Vec<String> = Vec::new();
        for (thing, _) in found {
            if !list.iter().any(|known| known.eq_ignore_ascii_case(&thing)) {
                list.push(thing);
            }
        }
        Self { list, rest }
    }
}

/// Every one of them in a text, with where it is written; none for what isn't
/// a thing in a text.
pub fn things_in(text: &str, only: Only) -> Vec<(String, Range<usize>)> {
    match only {
        Only::Iban => crate::iban::each_in(text),
        Only::Email => emails_in(text),
        Only::Starred | Only::Location | Only::Mentions => Vec::new(),
    }
}

fn emails_in(text: &str) -> Vec<(String, Range<usize>)> {
    let bytes = text.as_bytes();
    let mut found: Vec<(String, Range<usize>)> = Vec::new();
    for (at, _) in text.match_indices('@') {
        let named = |one: &u8| one.is_ascii_alphanumeric() || b"._%+-".contains(one);
        let before = bytes[..at].iter().rev().take_while(|one| named(one));
        let name = text[at - before.count()..at].trim_start_matches(['.', '-', '%', '+']);
        let start = at - name.len();
        // "ali@ornek.com@veli.com": the first one is an address already.
        if found.last().is_some_and(|(_, before)| start < before.end) {
            continue;
        }
        // In a link it is somebody's page, or a place's coordinates.
        if name.is_empty() || name.ends_with('.') || text[..start].ends_with('/') {
            continue;
        }
        let sited = |one: &u8| one.is_ascii_alphanumeric() || b".-".contains(one);
        let after = bytes[at + 1..].iter().take_while(|one| sited(one));
        let mut site = &text[at + 1..at + 1 + after.count()];
        // "ali@ornek.com.Yarın": the next sentence's word, cut at its "ı".
        if text[at + 1 + site.len()..].starts_with(char::is_alphanumeric) {
            site = site.rsplit_once('.').map_or("", |(site, _)| site);
        }
        let site = site.trim_end_matches(['.', '-']);
        let parts: Vec<&str> = site.split('.').collect();
        let last = parts.last().copied().unwrap_or_default();
        if parts.len() > 1
            && parts.iter().all(|part| !part.is_empty())
            && last.len() > 1
            && last.bytes().all(|one| one.is_ascii_alphabetic())
        {
            let end = at + 1 + site.len();
            found.push((text[start..end].to_owned(), start..end));
        }
    }
    found
}

/// What a text says without them: its lines, one after another. One that was
/// only there to say what they are goes too.
fn rest_of(text: &str, found: &[(String, Range<usize>)]) -> String {
    // In their place, where no text has it.
    const GONE: char = '\u{1}';
    let mut without = String::with_capacity(text.len());
    let mut at = 0;
    for (_, place) in found {
        let Some(before) = text.get(at..place.start) else {
            continue;
        };
        without.extend(before.chars().filter(|one| *one != GONE));
        without.push(GONE);
        at = place.end;
    }
    without.extend(text[at..].chars().filter(|one| *one != GONE));
    let mut lines: Vec<String> = Vec::new();
    let mut long = 0;
    for line in without.lines() {
        let whole = !line.contains(GONE);
        let parts = line.split(GONE).map(|part| {
            let apart = |one: char| one.is_whitespace() || (!whole && "-–:;,./|".contains(one));
            let words = part.trim_matches(apart).split_whitespace();
            words.collect::<Vec<_>>().join(" ")
        });
        let says = |part: &String| {
            let word = part.trim_matches(|one: char| !one.is_alphanumeric());
            !word.is_empty() && !SAYS_WHAT.contains(&&*crate::store::searchable(word))
        };
        let line = parts.filter(says).collect::<Vec<_>>().join(" … ");
        if line.is_empty() {
            continue;
        }
        long += line.chars().count();
        lines.push(line);
        if long > REST {
            break;
        }
    }
    let rest = lines.join(" · ");
    match rest.char_indices().nth(REST) {
        Some((end, _)) => format!("{}…", rest[..end].trim_end()),
        None => rest,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    // The one the standard shows: nobody's.
    const NUMBER: &str = "TR330006100519786457841326";

    fn emails(text: &str) -> Vec<String> {
        Things::of(text, Only::Email).list
    }

    #[test]
    fn an_address_is_found_in_what_is_around_it() {
        for text in [
            "ali@ornek.example",
            "Adresim: ali@ornek.example.",
            "(ali@ornek.example), oraya atarsın",
            "mailto:ali@ornek.example",
            "ali@ornek.example'e yaz",
            "ali@ornek.example.Yarın bakarım",
            "ali@ornek.example ve ALI@ornek.example",
        ] {
            assert_eq!(emails(text), ["ali@ornek.example"], "{text}");
        }
        assert_eq!(
            emails("a.b+c@mail.ornek.com.tr\nveli_2@ornek.net"),
            ["a.b+c@mail.ornek.com.tr", "veli_2@ornek.net"]
        );
    }

    #[test]
    fn what_only_has_an_at_sign_is_none() {
        for text in [
            "@905551112233 bakar mısın",
            "saat 5@ev",
            "ali@ornek",
            "ali@ornek.",
            "ali@ornek.5",
            "ali@.example",
            "ali@ornek..example",
            "https://ornek.example/@ali.veli/yazi",
            "https://harita.example/maps/@41.01,28.97,15z",
            "https://ornek.example/ali@ornek.example",
            "ığ@ornek.example",
            "@",
            "",
        ] {
            assert!(emails(text).is_empty(), "{text}: {:?}", emails(text));
        }
    }

    #[test]
    fn no_text_is_too_odd() {
        // One run into another: the first is an address, and the rest isn't.
        let things = Things::of("ali@ornek.example@veli.example yaz", Only::Email);
        assert_eq!(things.list, ["ali@ornek.example"]);
        assert_eq!(things.rest, "@veli.example yaz");
        // Whatever stands beside whatever, each is after the one before it.
        const PIECES: [&str; 8] = ["ab", "ab.ab", "@", ".", "ı", "/", " ", "\n"];
        for mut which in 0..PIECES.len().pow(6) {
            let mut text = String::new();
            while which > 0 {
                text.push_str(PIECES[which % PIECES.len()]);
                which /= PIECES.len();
            }
            let mut at = 0;
            for (thing, place) in things_in(&text, Only::Email) {
                assert!(place.start >= at && text[place.clone()] == thing, "{text}");
                at = place.end;
            }
            Things::of(&text, Only::Email);
        }
    }

    #[test]
    fn the_rest_is_what_else_it_says() {
        for (text, left) in [
            (
                "Kamp ücretini buraya atabilirsiniz\nTR33 0006 1005 1978 6457 8413 26\nAyşe Yılmaz",
                "Kamp ücretini buraya atabilirsiniz · Ayşe Yılmaz",
            ),
            (
                "IBAN: TR330006100519786457841326 - Ayşe Yılmaz",
                "Ayşe Yılmaz",
            ),
            ("İBAN:\nTR330006100519786457841326", ""),
            ("TR330006100519786457841326", ""),
            ("TR33 0006 1005 1978\n6457 8413 26 Ayşe", "Ayşe"),
        ] {
            let things = Things::of(text, Only::Iban);
            assert_eq!(things.list, [NUMBER], "{text}");
            assert_eq!(things.rest, left, "{text}");
        }
        let rest = |text: &str| Things::of(text, Only::Email).rest;
        assert_eq!(
            rest("Dekontu ali@ornek.example adresine de yollayın"),
            "Dekontu … adresine de yollayın"
        );
        assert_eq!(rest("E-posta: ali@ornek.example"), "");
        let long = rest(&"uzun ".repeat(REST));
        assert!(long.chars().count() <= REST);
        assert!(long.ends_with("uzun…"), "{long}");
    }
}
