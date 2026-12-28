"""Checks the app's languages (app/Strings.<Language>.cs) against each other
and against the code: a sentence that is missing, there twice, or with other
values in it than the English. Says nothing of how well it is translated.

    python tools/languages.py
    python tools/languages.py --new Swedish     begins app/Strings.Swedish.cs
"""

import re
import sys
from pathlib import Path

APP = Path(__file__).resolve().parent.parent / "app"
ENTRY = re.compile(r'^\s*\["((?:[^"\\]|\\.)*)"\]\s*=\s*"((?:[^"\\]|\\.)*)"', re.M)
VALUE = re.compile(r"\{\d+[^}]*\}")
# The word after a number, in each of its forms: {0:файл|файла|файлов}.
FORMS = re.compile(r"\{(\d+):([^{}|]*(?:\|[^{}|]*)+)\}")
SIGN = re.compile(r"\\U([0-9A-Fa-f]{8})")


def read(file):
    """A file, with an emoji written as its number (\\U0001F4F7) as itself."""
    return SIGN.sub(lambda sign: chr(int(sign[1], 16)), file.read_text(encoding="utf-8-sig"))


def tables():
    """Each language's own words, without its business categories."""
    for file in sorted(APP.glob("Strings.*.cs")):
        # The code's own, with a few words that change after a number.
        if file.name == "Strings.English.cs":
            continue
        text = read(file)
        entries = ENTRY.findall(re.split(r"\w+BusinessCategories\b", text)[0])
        if entries:
            yield file.name.split(".")[1], entries


def said():
    """What the code says through Strings.T, written out there."""
    for file in APP.rglob("*.cs"):
        if file.name.startswith("Strings.") or "obj" in file.parts or "bin" in file.parts:
            continue
        code = re.sub(r'"\s*\+\s*"', "", read(file))
        yield from re.findall(r'Strings\.T\("((?:[^"\\]|\\.)*)"\)', code)


def begin(language):
    """A new language's file: every sentence, in English until it is
    translated in its place."""
    file = APP / f"Strings.{language}.cs"
    if not re.fullmatch(r"[A-Z][A-Za-z]+", language) or file.exists():
        sys.exit(f"{file.name} is there already, or isn't a language's name in English.")
    text = (APP / "Strings.Turkish.cs").read_text(encoding="utf-8")
    text = re.sub(
        r'^( *\["((?:[^"\\]|\\.)*)"\] = )"(?:[^"\\]|\\.)*"',
        lambda entry: f'{entry[1]}"{entry[2].split("|")[0]}"',
        text[text.index("namespace "):],
        flags=re.M,
    )
    text = re.sub(r"\bTurkish(BusinessCategories)?(?= = new\()", rf"{language}\1", text)
    head = f"// The {language} table: the app's English, as in Strings.Turkish.cs, to its\n// {language}. docs/LANGUAGES.md says what else a language needs.\n\n"
    file.write_text(head + text, encoding="utf-8", newline="\n")
    print(f"app/{file.name} is ready to be translated; docs/LANGUAGES.md says what comes next.")


def forms(entries):
    """The sentences whose word after a number has more or fewer forms than
    the language has elsewhere, or goes by a number that isn't there."""
    found = [(key, one) for key, words in entries for one in FORMS.finditer(words)]
    counts = [one[2].count("|") + 1 for _, one in found]
    most = max(set(counts), key=counts.count, default=0)
    for (key, one), count in zip(found, counts):
        if count != most:
            yield f"{count} forms after a number, not {most}: {key}"
        if not re.search(rf"\{{{one[1]}[:}}]", key):
            yield f"no number {one[1]} in it: {key}"


def main():
    languages = dict(tables())
    every = set(said()).union(*({key for key, _ in entries} for entries in languages.values()))
    wrong = 0
    for language, entries in languages.items():
        keys = [key for key, _ in entries]
        found = [f"missing: {key}" for key in sorted(every - set(keys))]
        found += [f"there twice: {key}" for key in sorted({key for key in keys if keys.count(key) > 1})]
        found += [f"other values in it: {key}" for key, words in entries if sorted(VALUE.findall(key)) != sorted(VALUE.findall(FORMS.sub("", words)))]
        found += list(forms(entries))
        found += [f"other *bold* in it: {key}" for key, words in entries if key.count("*") != words.count("*")]
        found += [f"empty: {key}" for key, words in entries if not words]
        left = sum(key.split("|")[0] == words for key, words in entries)
        rest = f", {left} still in English" if left > len(keys) / 10 else ""
        print(f"{language}: {len(keys)} sentences, {len(found)} to look at{rest}")
        for line in found:
            print("  " + line)
        wrong += len(found)
    return 1 if wrong else 0


if __name__ == "__main__":
    if sys.argv[1:2] == ["--new"] and len(sys.argv) == 3:
        begin(sys.argv[2])
    else:
        sys.exit(main())
