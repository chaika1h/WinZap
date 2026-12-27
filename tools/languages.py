"""Checks the app's languages (app/Strings.<Language>.cs) against each other
and against the code: a sentence that is missing, there twice, or with other
values in it than the English. Says nothing of how well it is translated.

    python tools/languages.py
"""

import re
import sys
from pathlib import Path

APP = Path(__file__).resolve().parent.parent / "app"
ENTRY = re.compile(r'^\s*\["((?:[^"\\]|\\.)*)"\]\s*=\s*"((?:[^"\\]|\\.)*)"', re.M)
VALUE = re.compile(r"\{\d+[^}]*\}")
SIGN = re.compile(r"\\U([0-9A-Fa-f]{8})")


def read(file):
    """A file, with an emoji written as its number (\\U0001F4F7) as itself."""
    return SIGN.sub(lambda sign: chr(int(sign[1], 16)), file.read_text(encoding="utf-8-sig"))


def tables():
    """Each language's own words, without its business categories."""
    for file in sorted(APP.glob("Strings.*.cs")):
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


def main():
    languages = dict(tables())
    every = set(said()).union(*({key for key, _ in entries} for entries in languages.values()))
    wrong = 0
    for language, entries in languages.items():
        keys = [key for key, _ in entries]
        found = [f"missing: {key}" for key in sorted(every - set(keys))]
        found += [f"there twice: {key}" for key in sorted({key for key in keys if keys.count(key) > 1})]
        found += [f"other values in it: {key}" for key, words in entries if sorted(VALUE.findall(key)) != sorted(VALUE.findall(words))]
        found += [f"other *bold* in it: {key}" for key, words in entries if key.count("*") != words.count("*")]
        found += [f"empty: {key}" for key, words in entries if not words]
        print(f"{language}: {len(keys)} sentences, {len(found)} to look at")
        for line in found:
            print("  " + line)
        wrong += len(found)
    return 1 if wrong else 0


if __name__ == "__main__":
    sys.exit(main())
