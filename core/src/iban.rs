//! Bank account numbers (IBANs) in a text, for a search for "iban" to find
//! them where that word isn't written. Two digits in each are made from the
//! others, so hardly anything else passes for one.

/// How long a country's are.
const COUNTRIES: [(&str, usize); 88] = [
    ("AD", 24),
    ("AE", 23),
    ("AL", 28),
    ("AT", 20),
    ("AZ", 28),
    ("BA", 20),
    ("BE", 16),
    ("BG", 22),
    ("BH", 22),
    ("BI", 27),
    ("BR", 29),
    ("BY", 28),
    ("CH", 21),
    ("CR", 22),
    ("CY", 28),
    ("CZ", 24),
    ("DE", 22),
    ("DJ", 27),
    ("DK", 18),
    ("DO", 28),
    ("EE", 20),
    ("EG", 29),
    ("ES", 24),
    ("FI", 18),
    ("FK", 18),
    ("FO", 18),
    ("FR", 27),
    ("GB", 22),
    ("GE", 22),
    ("GI", 23),
    ("GL", 18),
    ("GR", 27),
    ("GT", 28),
    ("HN", 28),
    ("HR", 21),
    ("HU", 28),
    ("IE", 22),
    ("IL", 23),
    ("IQ", 23),
    ("IS", 26),
    ("IT", 27),
    ("JO", 30),
    ("KW", 30),
    ("KZ", 20),
    ("LB", 28),
    ("LC", 32),
    ("LI", 21),
    ("LT", 20),
    ("LU", 20),
    ("LV", 21),
    ("LY", 25),
    ("MC", 27),
    ("MD", 24),
    ("ME", 22),
    ("MK", 19),
    ("MN", 20),
    ("MR", 27),
    ("MT", 31),
    ("MU", 30),
    ("NI", 28),
    ("NL", 18),
    ("NO", 15),
    ("OM", 23),
    ("PK", 24),
    ("PL", 28),
    ("PS", 29),
    ("PT", 25),
    ("QA", 29),
    ("RO", 24),
    ("RS", 22),
    ("RU", 33),
    ("SA", 24),
    ("SC", 31),
    ("SD", 18),
    ("SE", 24),
    ("SI", 19),
    ("SK", 24),
    ("SM", 27),
    ("SO", 23),
    ("ST", 25),
    ("SV", 28),
    ("TL", 23),
    ("TN", 24),
    ("TR", 26),
    ("UA", 29),
    ("VA", 22),
    ("VG", 24),
    ("XK", 20),
];

/// How many digits there are in any of them, at least.
const FEWEST_DIGITS: usize = 8;

/// Every IBAN in a text, once each and in one piece, however it is written
/// there: in groups, with hyphens, over two lines, or with a zero and a one
/// read as the letters they look like.
pub fn ibans_in(text: &str) -> Vec<String> {
    let mut found: Vec<String> = Vec::new();
    for (iban, _) in each_in(text) {
        if !found.contains(&iban) {
            found.push(iban);
        }
    }
    found
}

/// Every one of them, with where in the text it is written.
pub fn each_in(text: &str) -> Vec<(String, std::ops::Range<usize>)> {
    // Half of the shortest one: hardly any text has as many.
    let digits = text.bytes().filter(u8::is_ascii_digit).take(FEWEST_DIGITS);
    if digits.count() < FEWEST_DIGITS {
        return Vec::new();
    }
    let letters: Vec<char> = text.chars().collect();
    let byte = |at: usize| letters[..at].iter().map(|letter| letter.len_utf8()).sum();
    let mut found = Vec::new();
    let mut at = 0;
    while at + 1 < letters.len() {
        let begins = at == 0 || !letters[at - 1].is_alphanumeric();
        match begins.then(|| iban_at(&letters[at..])).flatten() {
            Some((iban, length)) => {
                found.push((iban, byte(at)..byte(at + length)));
                at += length;
            }
            None => at += 1,
        }
    }
    found
}

/// The one that begins here, and how much of the text it is.
fn iban_at(text: &[char]) -> Option<(String, usize)> {
    let country: String = text
        .get(..2)?
        .iter()
        .collect::<String>()
        .to_ascii_uppercase();
    let at = COUNTRIES
        .binary_search_by(|(code, _)| (*code).cmp(&country))
        .ok()?;
    let long = COUNTRIES[at].1;
    let mut iban = country;
    let mut length = 2;
    // What is between two groups: a space or a hyphen, or a line's end.
    let mut between = 0;
    while iban.len() < long {
        let letter = *text.get(length)?;
        length += 1;
        if letter.is_ascii_alphanumeric() {
            iban.push(letter.to_ascii_uppercase());
            between = 0;
        } else if between < 3 && (letter.is_whitespace() || "-–.".contains(letter)) {
            between += 1;
        } else {
            return None;
        }
    }
    if text.get(length).is_some_and(|next| next.is_alphanumeric()) {
        return None;
    }
    // Letters are only banks' names in them: "at 12 ..." and a few words would
    // pass for one now and then.
    let digits = iban.bytes().filter(u8::is_ascii_digit).count();
    if digits * 2 < long {
        return None;
    }
    if is_iban(&iban) {
        return Some((iban, length));
    }
    let digits = iban[2..].replace('O', "0").replace(['I', 'L'], "1");
    let mended = format!("{}{digits}", &iban[..2]);
    is_iban(&mended).then_some((mended, length))
}

/// Whether the check digits are right: the number, with its first four moved
/// to its end and each letter as two digits (A is 10), leaves 1 over 97.
fn is_iban(iban: &str) -> bool {
    let (first, rest) = iban.split_at(4);
    if !first[2..].bytes().all(|one| one.is_ascii_digit()) {
        return false;
    }
    let over = rest.chars().chain(first.chars()).try_fold(0, |over, one| {
        let value = one.to_digit(36)?;
        Some((over * if value > 9 { 100 } else { 10 } + value) % 97)
    });
    over == Some(1)
}

/// How each of them may begin, for an index of every three letters: the
/// country and the first check digit. With a space between, only where words
/// don't end so: in "de " or "no " about every message has one.
pub fn beginnings() -> impl Iterator<Item = String> {
    const APART: [&str; 4] = ["GB", "NL", "PL", "TR"];
    COUNTRIES
        .iter()
        .flat_map(|&(country, _)| (0..=9).map(move |digit| format!("{country}{digit}")))
        .chain(APART.map(|country| format!("{country} ")))
}

/// Whether a search is for any of them.
pub fn is_asked_for(query: &str) -> bool {
    query
        .trim()
        .replace(['ı', 'İ'], "i")
        .eq_ignore_ascii_case("iban")
}

#[cfg(test)]
mod tests {
    use super::*;

    // The ones the standard and Wikipedia show: nobody's.
    const TURKISH: &str = "TR330006100519786457841326";
    const BRITISH: &str = "GB82WEST12345698765432";

    #[test]
    fn an_iban_is_found_however_it_is_written() {
        for text in [
            "TR330006100519786457841326",
            "tr33 0006 1005 1978 6457 8413 26",
            "Hesap: TR33-0006-1005-1978-6457-8413-26, teşekkürler",
            "TR 33 0006 1005 1978 6457 8413 26.",
            "IBAN TR33 0006 1005 1978\n6457 8413 26\nTutar 150",
            "TR33 OOO6 l005 I978 6457 84l3 26",
        ] {
            assert_eq!(ibans_in(text), [TURKISH], "{text}");
        }
        let two = format!("{BRITISH} / GB82 WEST 1234 5698 7654 32 / {TURKISH}");
        assert_eq!(ibans_in(&two), [BRITISH, TURKISH]);
    }

    #[test]
    fn what_only_looks_like_one_is_none() {
        for text in [
            "TR330006100519786457841327",
            "TR3300061005197864578413267",
            "XTR330006100519786457841326",
            "TR33 0006 1005",
            "TR33 0006 1005 (1978) 6457 8413 26",
            "XX330006100519786457841326",
            "AT 10 pm by the DE side, NO 5",
            "at 10 beni gelirim tamam",
            "at 10 saat gelirim kahve",
            "",
        ] {
            assert!(ibans_in(text).is_empty(), "{text}");
        }
    }

    #[test]
    fn the_word_alone_asks_for_them() {
        for query in ["iban", " IBAN ", "İban", "ıban"] {
            assert!(is_asked_for(query), "{query}");
        }
        assert!(!is_asked_for("ibanez") && !is_asked_for("ziraat iban"));
    }

    #[test]
    fn the_countries_are_in_order() {
        assert!(COUNTRIES.is_sorted());
        let shortest = COUNTRIES.iter().map(|(_, long)| *long).min().unwrap();
        assert_eq!(FEWEST_DIGITS, shortest.div_ceil(2));
    }
}
